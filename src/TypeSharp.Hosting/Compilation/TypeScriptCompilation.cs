using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using TypeSharp.Semantics.Symbols;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Diagnostics;
using TypeSharp.Syntax.SyntaxTree;
using TypeSharp.VM.Bytecode;

namespace TypeSharp.Hosting.Compilation;

public sealed class CompiledModule
{
    public string ModuleId { get; }
    public string SourcePath { get; }
    public string DisplayName { get; }
    public BytecodeModule Bytecode { get; }
    public BoundSourceFile? BoundTree { get; }

    public CompiledModule(string moduleId, string sourcePath, string displayName,
        BytecodeModule bytecode, BoundSourceFile? boundTree)
    {
        ModuleId = moduleId;
        SourcePath = sourcePath;
        DisplayName = displayName;
        Bytecode = bytecode;
        BoundTree = boundTree;
    }
}

public sealed class CompilationUnit
{
    public string FilePath { get; }
    public string ModuleId { get; }
    public SourceFileSyntax SyntaxTree { get; }
    public List<string> Imports { get; } = new();
    public List<string> Exports { get; } = new();
    public Dictionary<string, string> ImportMap { get; } = new();
    public List<ExportDeclarationSyntax> ExportDeclarations { get; } = new();
    public SourceLocation GetLocation() => new(FilePath, 1, 1, 0);

    public CompilationUnit(string filePath, string moduleId, SourceFileSyntax syntaxTree)
    {
        FilePath = filePath;
        ModuleId = moduleId;
        SyntaxTree = syntaxTree;
    }
}

public sealed class TypeScriptCompilation
{
    private readonly string _sourceRoot;
    private readonly List<string> _sourceFiles = new();
    private readonly DiagnosticBag _diagnostics = new();
    private readonly Dictionary<string, CompilationUnit> _units = new();
    private readonly Dictionary<string, CompiledModule> _compiledModules = new();
    private readonly IReadOnlyDictionary<string, Symbol>? _globalSymbols;
    private readonly List<string> _moduleOrder = new();

    public DiagnosticBag Diagnostics => _diagnostics;

    /// <summary>
    /// RT-55 stage 3b: emit receiver guards for typed calls and getters. The runtime builder sets this from
    /// <c>ThrowOnNullishMemberRead</c>; false produces the pre-stage-3 bytecode and image version.
    /// </summary>
    public bool EmitNullishReceiverGuards { get; set; } = true;
    public IReadOnlyDictionary<string, CompiledModule> CompiledModules => _compiledModules;
    // RT-97: text to compile in place of what a file holds, by full path.
    internal IReadOnlyDictionary<string, string>? Sources { get; init; }

    /// <summary>
    /// Ids of the successfully compiled modules in dependency (topological) order:
    /// every module appears after all the modules it imports. Module initialisers
    /// must run in this order. Filled by <see cref="Compile"/>.
    /// </summary>
    public IReadOnlyList<string> ModuleOrder => _moduleOrder;

    public TypeScriptCompilation(string sourceRoot, IReadOnlyDictionary<string, Symbol>? globalSymbols = null)
    {
        _sourceRoot = Path.GetFullPath(sourceRoot);
        _globalSymbols = globalSymbols;
    }

    public void AddSourceFile(string filePath)
    {
        if (IsExecutableTypeScriptFile(filePath))
            _sourceFiles.Add(Path.GetFullPath(filePath));
    }

    public void AddSourceDirectory(string directory)
    {
        _sourceFiles.AddRange(DiscoverSourceFiles(directory).Select(f => Path.GetFullPath(f)));
    }

    internal static IEnumerable<string> DiscoverSourceFiles(string directory)
    {
        if (!Directory.Exists(directory)) return Array.Empty<string>();
        return Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .Where(IsExecutableTypeScriptFile);
    }

    public static bool IsExecutableTypeScriptFile(string filePath)
    {
        return filePath.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) &&
               !filePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase);
    }

    public static string ComputeModuleId(string filePath, string sourceRoot)
    {
        var fullRoot = Path.GetFullPath(sourceRoot);
        var fullPath = Path.GetFullPath(filePath);

        var relative = Path.GetRelativePath(fullRoot, fullPath);
        var withoutExt = Path.ChangeExtension(relative, null);
        var moduleId = withoutExt.Replace('\\', '/').TrimStart('/');
        if (moduleId.EndsWith("/main", StringComparison.Ordinal))
            return moduleId[..^5];
        if (moduleId == "main")
            return Path.GetFileName(fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return moduleId;
    }

    public void Parse()
    {
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in _sourceFiles)
        {
            if (!seenPaths.Add(file))
                continue;

            string moduleId = ComputeModuleId(file, _sourceRoot);

            try
            {
                string source = Sources?.GetValueOrDefault(file) ?? File.ReadAllText(file);
                var lexer = new Lexer(source, file);
                var tokens = lexer.Tokenize();

                var parser = new TypeSharp.Syntax.Parser.Parser(tokens);
                var syntaxTree = parser.Parse(file);

                if (parser.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                {
                    foreach (var d in parser.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
                    {
                        var diag = new Diagnostic(DiagnosticSeverity.Error, d.Message, d.Location, d.Code)
                        {
                            ModuleId = moduleId
                        };
                        _diagnostics.Add(diag);
                    }
                    continue;
                }

                if (_units.TryGetValue(moduleId, out var existing) &&
                    !string.Equals(existing.FilePath, file, StringComparison.Ordinal))
                {
                    _diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                        $"Duplicate module ID '{moduleId}': source '{file}' conflicts with '{existing.FilePath}'.",
                        new SourceLocation(file, 1, 1, 0), DiagnosticCode.TS3001)
                    {
                        ModuleId = moduleId
                    });
                    continue;
                }

                var unit = new CompilationUnit(file, moduleId, syntaxTree);

                CollectImportsAndExports(unit, syntaxTree);
                _units[moduleId] = unit;
            }
            catch (Exception ex)
            {
                var loc = new SourceLocation(file, 1, 1, 0);
                _diagnostics.Error($"Failed to parse {Path.GetFileName(file)}: {ex.Message}", loc,
                    DiagnosticCode.TS3001);
            }
        }
    }

    private void CollectImportsAndExports(CompilationUnit unit, SourceFileSyntax syntaxTree)
    {
        foreach (var member in syntaxTree.Members)
        {
            if (member is ImportDeclarationSyntax import)
            {
                if (!ValidateImportAttributes(unit, import))
                    continue;

                string importPath = ResolveImportPath(unit.FilePath, import.ModulePath, import.Range.Start);
                if (string.IsNullOrEmpty(importPath))
                    continue;
                string importModuleId = ComputeModuleId(importPath, _sourceRoot);
                unit.Imports.Add(importModuleId);
                unit.ImportMap[import.ModulePath] = importModuleId;
            }

            if (member is ExportDeclarationSyntax export)
            {
                unit.ExportDeclarations.Add(export);
                if (export.ModulePath != null)
                {
                    string exportPath = ResolveImportPath(unit.FilePath, export.ModulePath, export.Range.Start);
                    if (string.IsNullOrEmpty(exportPath))
                        continue;
                    string exportModuleId = ComputeModuleId(exportPath, _sourceRoot);
                    unit.Imports.Add(exportModuleId);
                    unit.ImportMap[export.ModulePath] = exportModuleId;
                }
            }

            if (member is DeclarationSyntax decl && decl.Modifiers.Any(m => m.Token.Kind == Syntax.TokenKind.ExportKeyword))
            {
                string? name = GetDeclarationName(decl);
                if (name != null)
                    unit.Exports.Add(decl.Modifiers.Any(m => m.Token.Kind == Syntax.TokenKind.DefaultKeyword) ? "default" : name);
            }

            if (member is VariableDeclarationSyntax { IsExported: true } variable)
            {
                unit.Exports.Add(variable.ExportName ?? variable.Name);
            }

            if (member is VariableDeclarationListSyntax list)
            {
                foreach (var declaration in list.Declarations.Where(d => d.IsExported))
                    unit.Exports.Add(declaration.ExportName ?? declaration.Name);
            }
        }
    }

    private bool ValidateImportAttributes(CompilationUnit unit, ImportDeclarationSyntax import)
    {
        foreach (var attribute in import.Attributes)
        {
            _diagnostics.Error(
                $"Unsupported import attribute '{attribute.Key}: {attribute.Value}' in '{unit.ModuleId}'",
                import.Range.Start,
                DiagnosticCode.TS3002);
            return false;
        }

        return true;
    }

    private string ResolveImportPath(string fromFile, string importPath, SourceLocation location)
    {
        if (!importPath.StartsWith("./", StringComparison.Ordinal) &&
            !importPath.StartsWith("../", StringComparison.Ordinal))
        {
            _diagnostics.Error(
                $"Only relative ESM imports are supported: '{importPath}'",
                location,
                DiagnosticCode.TS3002);
            return string.Empty;
        }

        var dir = Path.GetDirectoryName(fromFile) ?? "";
        var resolved = Path.GetFullPath(Path.Combine(dir, importPath));

        if (!resolved.EndsWith(".ts", StringComparison.OrdinalIgnoreCase))
            resolved += ".ts";

        var root = Path.GetFullPath(_sourceRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullResolved = Path.GetFullPath(resolved);
        if (!fullResolved.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            _diagnostics.Error(
                $"Import '{importPath}' from '{ComputeModuleId(fromFile, _sourceRoot)}' escapes the source root",
                location,
                DiagnosticCode.TS3002);
            return string.Empty;
        }

        return fullResolved;
    }

    private static string? GetDeclarationName(DeclarationSyntax decl)
    {
        return decl switch
        {
            FunctionDeclarationSyntax func => func.Name,
            ClassDeclarationSyntax cls => cls.Name,
            InterfaceDeclarationSyntax iface => iface.Name,
            EnumDeclarationSyntax en => en.Name,
            TypeAliasDeclarationSyntax alias => alias.Name,
            _ => null
        };
    }

    public void ResolveImports()
    {
        foreach (var unit in _units.Values)
        {
            var missing = unit.Imports.Distinct(StringComparer.Ordinal).Where(i => !_units.ContainsKey(i)).ToList();
            foreach (var m in missing)
            {
                var loc = unit.GetLocation();
                _diagnostics.Error(
                    $"Module '{m}' not found (imported by '{unit.ModuleId}')",
                    loc, DiagnosticCode.TS3002);
            }

            var cycles = DetectCycles(unit);
            if (cycles != null)
            {
                var loc = unit.GetLocation();
                _diagnostics.Error(
                    $"Circular dependency detected: {cycles}",
                    loc, DiagnosticCode.TS3003);
            }
        }
    }

    private string? DetectCycles(CompilationUnit unit)
    {
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var path = new List<string>();
        return DfsCycle(unit.ModuleId, visiting, path);
    }

    private string? DfsCycle(string moduleId, HashSet<string> visiting, List<string> path)
    {
        if (visiting.Contains(moduleId))
        {
            var start = path.IndexOf(moduleId);
            var cycle = start >= 0 ? path.Skip(start).Concat(new[] { moduleId }) : path.Append(moduleId);
            return string.Join(" -> ", cycle);
        }

        if (!_units.TryGetValue(moduleId, out var unit))
            return null;

        visiting.Add(moduleId);
        path.Add(moduleId);
        foreach (var imp in unit.Imports)
        {
            var cycle = DfsCycle(imp, visiting, path);
            if (cycle != null) return cycle;
        }

        path.RemoveAt(path.Count - 1);
        visiting.Remove(moduleId);
        return null;
    }

    // Test hook (RT-12 differential tests): compile every Error subclass as an ordinary class.
    internal bool DisableErrorLane { get; set; }

    // Test hook: false keeps the GC-15 lane diagnostics instead of retrying the unit as ordinary classes.
    internal bool RetryDeclinedErrorSubclasses { get; set; } = true;

    public Dictionary<string, BoundSourceFile> Bind()
    {
        var boundFiles = new Dictionary<string, BoundSourceFile>();
        var moduleExports = new Dictionary<string, Dictionary<string, Symbol>>();
        var sortedModules = TopologicalSort();

        foreach (var moduleId in sortedModules)
        {
            if (!_units.TryGetValue(moduleId, out var unit))
                continue;

            try
            {
                Binder NewBinder(bool laneOff)
                {
                    var created = new Binder { OrdinaryErrorModuleId = unit.ModuleId, DisableErrorLane = laneOff || DisableErrorLane };
                    if (_globalSymbols != null)
                        created.AddGlobalSymbols(_globalSymbols);

                    foreach (var (rawPath, modId) in unit.ImportMap)
                    {
                        if (moduleExports.TryGetValue(modId, out var exports))
                            created.AddImportedSymbols(rawPath, exports);
                    }
                    return created;
                }

                var binder = NewBinder(laneOff: false);
                var boundTree = binder.Bind(unit.SyntaxTree);
                // RT-12b: the GC-15 lane accepts only a narrow Error subclass shape. A unit it
                // declines is bound again as ordinary classes over the builtin Error family;
                // a unit the lane accepts keeps its exact bytecode.
                // A unit the lane bound but that still fails (for example `this.name = ...` in the
                // constructor, which the lane shape has no member for) is retried the same way.
                if (!DisableErrorLane && RetryDeclinedErrorSubclasses && binder.Diagnostics.HasErrors &&
                    (binder.BoundThroughErrorLane || binder.Diagnostics.GetErrors().Any(d => d.Code == DiagnosticCode.TS2001 &&
                        d.Message.StartsWith("Error subclass:", StringComparison.Ordinal))))
                {
                    binder = NewBinder(laneOff: true);
                    boundTree = binder.Bind(unit.SyntaxTree);
                }
                foreach (var member in boundTree.Members)
                {
                    if (member is BoundFunctionDeclaration { Symbol: var declared })
                        declared.OwnerModuleId = moduleId;
                }

                if (binder.Diagnostics.HasErrors)
                {
                    foreach (var d in binder.Diagnostics.GetErrors())
                    {
                        var diag = new Diagnostic(DiagnosticSeverity.Error, d.Message, d.Location, d.Code)
                        {
                            ModuleId = moduleId
                        };
                        _diagnostics.Add(diag);
                    }
                    continue;
                }

                foreach (var d in binder.Diagnostics.GetWarnings())
                {
                    var diag = new Diagnostic(DiagnosticSeverity.Warning, d.Message, d.Location, d.Code)
                    {
                        ModuleId = moduleId
                    };
                    _diagnostics.Add(diag);
                }

                var exportsForModule = new Dictionary<string, Symbol>(binder.Exports, StringComparer.Ordinal);
                ApplyExportDeclarations(unit, binder.ModuleSymbols, moduleExports, exportsForModule);
                moduleExports[moduleId] = exportsForModule;
                boundFiles[moduleId] = boundTree;
            }
            catch (Exception ex)
            {
                var loc = unit.GetLocation();
                _diagnostics.Error($"Failed to bind '{moduleId}': {ex.Message}", loc, DiagnosticCode.TS3004);
            }
        }

        return boundFiles;
    }

    private void ApplyExportDeclarations(
        CompilationUnit unit,
        IReadOnlyDictionary<string, Symbol> localSymbols,
        IReadOnlyDictionary<string, Dictionary<string, Symbol>> moduleExports,
        Dictionary<string, Symbol> exports)
    {
        foreach (var declaration in unit.ExportDeclarations)
        {
            if (declaration.ExportKind == ExportDeclarationKind.Star)
            {
                if (declaration.ModulePath == null ||
                    !unit.ImportMap.TryGetValue(declaration.ModulePath, out var starModuleId) ||
                    !moduleExports.TryGetValue(starModuleId, out var starExports))
                    continue;

                foreach (var (name, symbol) in starExports)
                {
                    if (name == "default")
                        continue;
                    if (exports.TryGetValue(name, out var existing) && !ReferenceEquals(existing, symbol))
                    {
                        _diagnostics.Error(
                            $"Ambiguous star re-export '{name}' in module '{unit.ModuleId}'",
                            declaration.Range.Start,
                            DiagnosticCode.TS3002);
                        continue;
                    }
                    exports[name] = symbol;
                }
                continue;
            }

            var sourceExports = localSymbols;
            if (declaration.ModulePath != null)
            {
                if (!unit.ImportMap.TryGetValue(declaration.ModulePath, out var sourceModuleId) ||
                    !moduleExports.TryGetValue(sourceModuleId, out var importedExports))
                    continue;
                sourceExports = importedExports;
            }

            foreach (var specifier in declaration.Specifiers)
            {
                var exportedName = specifier.Alias ?? specifier.Name;
                if (!sourceExports.TryGetValue(specifier.Name, out var symbol))
                {
                    _diagnostics.Error(
                        $"Cannot export '{specifier.Name}' from module '{unit.ModuleId}' because it is not defined",
                        specifier.Range.Start,
                        DiagnosticCode.TS3002);
                    continue;
                }

                exports[exportedName] = symbol;
            }
        }
    }

    private List<string> TopologicalSort()
    {
        var visited = new HashSet<string>();
        var result = new List<string>();

        foreach (var moduleId in _units.Keys)
            Visit(moduleId, visited, result);

        return result;

        void Visit(string id, HashSet<string> vis, List<string> res)
        {
            if (!vis.Add(id)) return;
            if (_units.TryGetValue(id, out var unit))
            {
                foreach (var imp in unit.Imports)
                    Visit(imp, vis, res);
            }
            res.Add(id);
        }
    }

    private static Dictionary<string, Symbol> ExtractExports(BoundSourceFile boundTree)
    {
        var exports = new Dictionary<string, Symbol>();

        foreach (var member in boundTree.Members)
        {
            switch (member)
            {
                case BoundFunctionDeclaration func when func.Symbol.IsExported:
                    exports[func.Symbol.Name] = func.Symbol;
                    break;
                case BoundClassDeclaration cls when cls.Symbol.IsExported:
                    exports[cls.Symbol.Name] = cls.Symbol;
                    break;
                case BoundInterfaceDeclaration iface when iface.Symbol.IsExported:
                    exports[iface.Symbol.Name] = iface.Symbol;
                    break;
                case BoundEnumDeclaration en when en.Symbol.IsExported:
                    exports[en.Symbol.Name] = en.Symbol;
                    break;
                case BoundVariableDeclaration variable when variable.Symbol is LocalSymbol { IsExported: true }:
                    exports[variable.Symbol.Name] = variable.Symbol;
                    break;
            }
        }

        return exports;
    }

    // RT-87: the runtime finds the accessors of an object by its plain class name. A class with
    // instance accessors (own or inherited) therefore cannot share its name with another declaration
    // or take a name the runtime allocates itself. The one exception: separate modules that all give
    // the name accessors of their own, which only the proof-table link schemes can link (the linker
    // renames their functions, DuplicateClassValidator rejects every other such pair). Those names
    // are returned so that their accessors stay out of dynamic dispatch.
    private HashSet<string> ValidateAccessorClassIdentity(Dictionary<string, BoundSourceFile> boundFiles)
    {
        var shared = new HashSet<string>(StringComparer.Ordinal);
        var declarations = boundFiles.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .SelectMany(pair => pair.Value.ClassDeclarations
                .OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column)
                .Select(d => (Module: pair.Key, Declaration: d)))
            .GroupBy(x => x.Declaration.Name, StringComparer.Ordinal);
        foreach (var group in declarations)
        {
            var entries = group.ToArray();
            if (!entries.Any(e => Binder.HasInstanceAccessors(e.Declaration.Type)))
                continue;
            if (group.Key == "Object" || Binder.IsBuiltinErrorName(group.Key))
            {
                _diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                    $"Class '{group.Key}' has instance accessors and takes the name of a built-in; rename it",
                    entries[0].Declaration.Location, DiagnosticCode.TS2001) { ModuleId = entries[0].Module });
                continue;
            }
            if (entries.Length == 1)
                continue;
            if (entries.Select(e => e.Module).Distinct(StringComparer.Ordinal).Count() == entries.Length &&
                entries.All(e => Binder.HasInstanceAccessors(e.Declaration.Type)))
                shared.Add(group.Key);
            else
                _diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                    $"Class '{group.Key}' is declared more than once (in '{entries[0].Module}' and '{entries[1].Module}') " +
                    "and has instance accessors; class names with accessors must be unique. Rename one of them.",
                    entries[1].Declaration.Location, DiagnosticCode.TS2001) { ModuleId = entries[1].Module });
        }
        return shared;
    }

    // RT-97: a `super.m(...)` that classes sharing a name could send to another method is rejected.
    private void ValidateSuperCallTargets(Dictionary<string, BoundSourceFile> boundFiles, ClassNameIndex classNames)
    {
        foreach (var (moduleId, file) in boundFiles.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            foreach (var call in file.SuperCalls)
                if (classNames.SuperProblem(call) is { } problem)
                    _diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                        $"'super.{call.Method}' cannot be resolved: {problem}. Rename one of them.",
                        call.Location, DiagnosticCode.TS2001) { ModuleId = moduleId });
    }

    public Dictionary<string, CompiledModule> Compile()
    {
        Parse();

        if (_diagnostics.HasErrors)
            return _compiledModules;

        ResolveImports();

        var boundFiles = Bind();

        if (_diagnostics.HasErrors)
            return _compiledModules;

        var sharedAccessorClasses = ValidateAccessorClassIdentity(boundFiles);

        if (_diagnostics.HasErrors)
            return _compiledModules;

        var classNames = new ClassNameIndex(boundFiles.Values.SelectMany(file => file.ClassDeclarations));
        ValidateSuperCallTargets(boundFiles, classNames);

        if (_diagnostics.HasErrors)
            return _compiledModules;

        bool lineage = boundFiles.Values.Any(file => file.UsesClassLineage);
        foreach (var moduleId in TopologicalSort())
        {
            if (!boundFiles.TryGetValue(moduleId, out var boundTree))
                continue;
            try
            {
                var irGen = new IRGenerator
                {
                    ForceClassLineage = lineage,
                    EmitNullishReceiverGuards = EmitNullishReceiverGuards,
                    SharedAccessorClasses = sharedAccessorClasses,
                    ClassNames = classNames,
                };
                var moduleIR = irGen.Generate(boundTree);

                var pipeline = new TypeSharp.IR.Optimizations.IRPipeline();
                foreach (var func in moduleIR.Functions)
                    pipeline.Optimize(func);

                var bytecode = BytecodeCompiler.Compile(moduleIR);
                var unit = _units[moduleId];

                var displayName = Path.GetFileNameWithoutExtension(unit.FilePath);
                var compiled = new CompiledModule(moduleId, unit.FilePath, displayName, bytecode, boundTree);
                _compiledModules[moduleId] = compiled;
                _moduleOrder.Add(moduleId);
            }
            catch (Exception ex)
            {
                var loc = _units.TryGetValue(moduleId, out var u) ? u.GetLocation() : new SourceLocation(moduleId, 1, 1, 0);
                _diagnostics.Error($"Failed to compile '{moduleId}': {ex.Message}", loc, DiagnosticCode.TS4001);
            }
        }

        return _compiledModules;
    }
}
