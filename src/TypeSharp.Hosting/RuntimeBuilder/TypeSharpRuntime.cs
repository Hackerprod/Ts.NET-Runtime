using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using TypeSharp.Hosting.HotReload;
using TypeSharp.Hosting.Compilation;
using TypeSharp.Interop.HostExports;
using TypeSharp.Semantics.Binder;
using TypeSharp.Semantics.Symbols;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using MethodOperand = TypeSharp.IR.MethodOperand;

namespace TypeSharp.Hosting;

public sealed class TypeSharpRuntimeBuilder
{
    private readonly List<string> _sourceDirectories = new();
    private readonly List<string> _sourceFiles = new();
    private readonly VMRuntimeLimits _limits = new();
    private readonly VMRuntimeOptions _vmOptions = new();
    private readonly HostRegistry _hostRegistry = new();
    private readonly HotReloadOptions _hotReloadOptions = new();
    private bool _hotReloadEnabled;
    private readonly Dictionary<string, object> _hostServices = new();

    public TypeSharpRuntimeBuilder AddSourceDirectory(string path)
    {
        _sourceDirectories.Add(path);
        return this;
    }

    public TypeSharpRuntimeBuilder AddSourceFile(string path)
    {
        if (TypeScriptCompilation.IsExecutableTypeScriptFile(path))
            _sourceFiles.Add(path);
        return this;
    }

    public TypeSharpRuntimeBuilder EnableHotReload()
    {
        _hotReloadEnabled = true;
        return this;
    }

    public TypeSharpRuntimeBuilder ConfigureHotReload(Action<HotReloadOptions> configure)
    {
        configure(_hotReloadOptions);
        return this;
    }

    public TypeSharpRuntimeBuilder ConfigureLimits(Action<VMRuntimeLimits> configure)
    {
        configure(_limits);
        return this;
    }

    /// <summary>
    /// Maximum number of script call frames alive at once (<see cref="VMRuntimeLimits.MaximumRecursionDepth"/>, default
    /// 10,000). Deeper recursion throws a catchable script <c>RangeError: Maximum call stack size exceeded</c>. Each frame
    /// is charged about 2.5 KB against <see cref="VMRuntimeLimits.MaximumMemoryBytes"/> when a quota is set. Throws
    /// <see cref="ArgumentOutOfRangeException"/> for a value below 1. See docs/call-depth.md.
    /// </summary>
    public TypeSharpRuntimeBuilder MaximumCallStackDepth(int frames)
    {
        if (frames < 1)
            throw new ArgumentOutOfRangeException(nameof(frames), frames, "The call-stack depth must be at least 1.");
        _limits.MaximumRecursionDepth = frames;
        return this;
    }

    /// <summary>
    /// RT-55 stage 3. ON by default (JavaScript semantics): reading a member or element of <c>null</c> or
    /// <c>undefined</c> (<c>x.y</c>, <c>x[k]</c>, destructuring, a call or getter on a nullish typed receiver)
    /// throws a catchable <c>TypeError</c>. Pass <c>false</c> for the lenient reads of earlier versions
    /// (<c>undefined.y</c> yields <c>null</c>). The value is captured by <see cref="BuildAsync"/>; calling this
    /// afterwards does not change a runtime that was already built. See docs/null-reads.md.
    /// </summary>
    public TypeSharpRuntimeBuilder ThrowOnNullishMemberRead(bool enabled = true)
    {
        _vmOptions.ThrowOnNullishMemberRead = enabled;
        return this;
    }

    /// <summary>
    /// Marshals string-keyed host dictionaries (<c>Dictionary&lt;string,T&gt;</c>, <c>IDictionary</c>, <c>IReadOnlyDictionary</c>,
    /// <c>TsDictionary</c>) returned by host services as plain script objects of their entries instead of a bag of CLR
    /// properties (Count, Keys, ...). Off by default. Custom host functions marshal with <see cref="MarshalOptions"/>.
    /// </summary>
    public TypeSharpRuntimeBuilder HostDictionariesAsObjects(bool enabled = true)
    {
        _hostRegistry.MarshalOptions = enabled
            ? TypeSharp.Interop.Marshalling.MarshalOptions.DictionariesAsObjects
            : TypeSharp.Interop.Marshalling.MarshalOptions.Default;
        return this;
    }

    /// <summary>The options this builder marshals with; pass them to <c>Marshaller.FromManaged</c> inside a custom host function.</summary>
    public TypeSharp.Interop.Marshalling.MarshalOptions MarshalOptions => _hostRegistry.MarshalOptions;

    public TypeSharpRuntimeBuilder AddHostService(string name, object service)
    {
        _hostServices[name] = service;
        _hostRegistry.RegisterObject(name, service);
        return this;
    }

    public TypeSharpRuntimeBuilder RegisterHostFunction(string module, string name, Func<TsValue[], TsValue?> func)
    {
        var desc = new HostFunctionDescriptor(module, name, typeof(object), null, func);
        _hostRegistry.RegisterFunction(desc);
        return this;
    }

    public async Task<TypeSharpRuntime> BuildAsync()
    {
        var interpreter = new Interpreter(_limits, _vmOptions);
        var moduleManager = new TsModuleManager(interpreter);

        foreach (var (key, desc) in _hostRegistry.Functions)
        {
            interpreter.RegisterHostFunction(key, (name, args) => desc.Implementation(args));
        }
        foreach (var group in _hostRegistry.Functions.Values.GroupBy(f => f.FunctionName, StringComparer.Ordinal))
        {
            if (group.Count() == 1)
            {
                var desc = group.Single();
                interpreter.RegisterHostFunction(desc.FunctionName, (name, args) => desc.Implementation(args));
            }
        }

        var filesToLoad = new List<string>();

        foreach (var dir in _sourceDirectories)
            filesToLoad.AddRange(TypeScriptCompilation.DiscoverSourceFiles(dir));

        filesToLoad.AddRange(_sourceFiles.Where(TypeScriptCompilation.IsExecutableTypeScriptFile));

        string? configuredSourceRoot = null;
        IReadOnlyList<string> moduleOrder = Array.Empty<string>();
        if (filesToLoad.Count > 0)
        {
            var sourceRoot = DetermineSourceRoot(filesToLoad, _sourceDirectories);
            if (_sourceDirectories.Count == 1 && Directory.Exists(sourceRoot))
                configuredSourceRoot = sourceRoot;
            var compilation = new TypeScriptCompilation(sourceRoot, _hostRegistry.CreateGlobalSymbols())
            {
                EmitNullishReceiverGuards = interpreter.ThrowOnNullishMemberRead,
            };
            // On Linux, let compilation deduplicate normalized paths ordinally.
            var initialFiles = OperatingSystem.IsLinux()
                ? filesToLoad
                : filesToLoad.Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var file in initialFiles)
                compilation.AddSourceFile(file);

            var compiledModules = compilation.Compile();
            if (compilation.Diagnostics.HasErrors)
            {
                var diagnostics = string.Join(Environment.NewLine, compilation.Diagnostics.GetErrors());
                throw new InvalidOperationException($"Compilation failed:{Environment.NewLine}{diagnostics}");
            }

            DuplicateClassValidator.Validate(compiledModules.Values.Select(
                compiled => new DuplicateClassValidator.ModuleImage(compiled.ModuleId, compiled.SourcePath, compiled.Bytecode)));
            moduleOrder = compilation.ModuleOrder.ToArray();
            int generationId = moduleManager.Registry.NextGenerationId();
            foreach (var compiled in compiledModules.Values)
            {
                var module = moduleManager.RegisterCompiledModule(compiled.ModuleId, compiled.SourcePath, compiled.Bytecode, generationId);
                var legacyAlias = Path.ChangeExtension(Path.GetRelativePath(Directory.GetCurrentDirectory(), compiled.SourcePath), null)
                    .Replace('\\', '/').TrimStart('/');
                moduleManager.Registry.RegisterAlias(legacyAlias, module, compiled.SourcePath);
            }
        }

        HotReloadManager? hotReloadManager = null;
        if (_hotReloadEnabled)
        {
            hotReloadManager = new HotReloadManager();
        }

        var runtime = new TypeSharpRuntime(
            interpreter,
            moduleManager,
            _hostRegistry,
            hotReloadManager,
            _limits,
            configuredSourceRoot,
            _hotReloadOptions,
            moduleOrder);

        if (_hotReloadEnabled)
        {
            foreach (var directory in _sourceDirectories)
                runtime.WatchDirectory(directory);
            foreach (var file in _sourceFiles)
                runtime.WatchDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        }

        runtime.InitializeGeneration();

        return runtime;
    }

    internal static string DetermineSourceRoot(IReadOnlyList<string> files, IReadOnlyList<string> sourceDirectories)
    {
        if (sourceDirectories.Count == 1)
            return Path.GetFullPath(sourceDirectories[0]);

        var directories = files.Select(file => Path.GetDirectoryName(Path.GetFullPath(file))!).ToList();
        string root = directories.Aggregate(CommonDirectory);
        if (files.Count == 1 && Path.GetFileNameWithoutExtension(files[0]) == "main")
            root = Directory.GetParent(root)?.FullName ?? root;
        return root;
    }

    internal static string CommonDirectory(string left, string right)
    {
        var leftParts = Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar).Split(Path.DirectorySeparatorChar);
        var rightParts = Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar).Split(Path.DirectorySeparatorChar);
        int count = 0;
        while (count < leftParts.Length && count < rightParts.Length &&
               string.Equals(leftParts[count], rightParts[count], StringComparison.OrdinalIgnoreCase))
            count++;
        return string.Join(Path.DirectorySeparatorChar, leftParts.Take(count));
    }
}

public sealed class TypeSharpRuntime : IAsyncDisposable
{
    private readonly Interpreter _interpreter;
    private readonly TsModuleManager _moduleManager;
    private readonly HostRegistry _hostRegistry;
    private readonly HotReloadManager? _hotReloadManager;
    // RT-97: the source each image of a reloadable runtime was compiled from.
    private readonly ConditionalWeakTable<BytecodeModule, string> _imageSources = new();
    private readonly VMRuntimeLimits _limits;
    private readonly string? _configuredSourceRoot;
    private readonly HotReloadOptions _hotReloadOptions;
    private readonly List<FileSystemWatcher> _fileWatchers = new();
    private readonly SemaphoreSlim _reloadLock = new(1, 1);
    private readonly List<RuntimeGeneration> _retiredGenerations = new();
    private readonly object _generationLock = new();
    private readonly ConcurrentDictionary<string, byte> _pendingReloads = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer? _reloadDebounceTimer;
    private RuntimeGeneration? _activeGeneration;
    private readonly IReadOnlyList<string> _initialModuleOrder;
    private int _nextGenerationId;
    private bool _disposed;

    // Nombres reservados para el enlazado (§3.3 del plan): los builtins y
    // los intrínsecos ganan a las funciones de módulo en ambas vías de
    // resolución, así que nunca se renombran; los hosts solo están
    // reservados para operandos de Call (en InvokeCallable el módulo se
    // comprueba antes que el host). Se calculan una vez por runtime: no
    // existe ninguna vía de registro de hosts posterior a BuildAsync.
    private readonly IReadOnlySet<string> _callReservedNames;
    private readonly IReadOnlySet<string> _valueReservedNames;

    public ModuleRegistry Modules => _moduleManager.Registry;
    public HotReloadManager? HotReload => _hotReloadManager;
    public RuntimeGeneration? ActiveGeneration => _activeGeneration;
    public IReadOnlyList<RuntimeGeneration> RetiredGenerations
    {
        get
        {
            lock (_generationLock)
                return _retiredGenerations.ToList();
        }
    }
    public int NextGenerationId => Interlocked.Increment(ref _nextGenerationId);

    internal TypeSharpRuntime(
        Interpreter interpreter,
        TsModuleManager moduleManager,
        HostRegistry hostRegistry,
        HotReloadManager? hotReloadManager,
        VMRuntimeLimits limits,
        string? configuredSourceRoot,
        HotReloadOptions? hotReloadOptions = null,
        IReadOnlyList<string>? moduleInitOrder = null)
    {
        _initialModuleOrder = moduleInitOrder ?? Array.Empty<string>();
        _interpreter = interpreter;
        _moduleManager = moduleManager;
        _hostRegistry = hostRegistry;
        _hotReloadManager = hotReloadManager;
        _limits = limits;
        _configuredSourceRoot = configuredSourceRoot;
        _hotReloadOptions = hotReloadOptions ?? new HotReloadOptions();
        _nextGenerationId = 0;

        var valueReserved = new HashSet<string>(Builtins.Names, StringComparer.Ordinal);
        valueReserved.UnionWith(Interpreter.HigherOrderIntrinsicNames);
        _valueReservedNames = valueReserved;
        var callReserved = new HashSet<string>(valueReserved, StringComparer.Ordinal);
        callReserved.UnionWith(_interpreter.HostFunctionNames);
        callReserved.Add(BytecodeModule.NativeBigIntCallOperand);
        callReserved.Add(BytecodeModule.NativePromiseResolveCallOperand);
        callReserved.Add(Interpreter.PackedArrayConstructorCall);
        callReserved.Add(Interpreter.PackedArrayFromCall);
        _callReservedNames = callReserved;

        if (_hotReloadManager != null)
        {
            _reloadDebounceTimer = new Timer(_ => _ = ProcessPendingReloadsAsync(), null,
                Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    public void InitializeGeneration()
    {
        var modules = new Dictionary<string, TsModule>();
        // The generation map keeps the last active binding for each module name.
        var activeBindings = _moduleManager.Registry.Modules.Values.Where(m => m.IsActive).ToList();
        foreach (var mod in activeBindings)
        {
            modules[mod.Name] = mod;
        }

        int genId = NextGenerationId;
        var gen = new RuntimeGeneration(genId, modules, _initialModuleOrder) { SwappedAt = DateTime.UtcNow };
        PublishGeneration(gen);

        if (_hotReloadManager != null)
        {
            foreach (var module in modules.Values)
            {
                if (!File.Exists(module.FilePath))
                    continue;
                var source = File.ReadAllText(module.FilePath);
                _hotReloadManager.CommitSourceHash(module.FilePath, source);
                _imageSources.AddOrUpdate(module.Bytecode, source);
            }
        }
    }

    public GenerationLease? AcquireGeneration()
    {
        var gen = Volatile.Read(ref _activeGeneration);
        if (gen == null)
            return null;

        return new GenerationLease(gen, PruneRetiredGenerationsAfterLease);
    }

    public TsValue? InvokeWithLease(string functionName, TsValue[]? args = null) =>
        InvokeWithLease(functionName, args, CancellationToken.None);

    /// <inheritdoc cref="Invoke(string, TsValue[], CancellationToken)"/>
    public TsValue? InvokeWithLease(string functionName, TsValue[]? args, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var lease = AcquireGeneration();
        if (lease == null)
            throw new InvalidOperationException("No active generation");

        return ExecuteWithGeneration(lease.Generation, functionName, args, cancellationToken);
    }

    public TypeSharpFunctionHandle CreateFunctionHandle(string functionName)
    {
        using var lease = AcquireGeneration()
            ?? throw new InvalidOperationException("No active generation");
        ThrowIfInitializationFailed(lease.Generation);

        if (!lease.Generation.Modules.Values.Any(module => module.Bytecode.FunctionIndex.ContainsKey(functionName)))
            throw new InvalidOperationException($"Function '{functionName}' not found in generation {lease.Generation.Id}");

        return new TypeSharpFunctionHandle(this, lease.Generation, functionName);
    }

    internal TsValue? ExecuteWithGeneration(RuntimeGeneration generation, string functionName, TsValue[]? args,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfInitializationFailed(generation);
        foreach (var mod in generation.Modules.Values)
        {
            if (mod.Bytecode.FunctionIndex.ContainsKey(functionName))
            {
                var linkedName = ResolveLinkedEntryPoint(generation, mod, functionName);
                var linkedModule = GetInstalledLinkedModule(generation);
                var context = _interpreter.CreateContext(generation.ModuleGlobals, cancellationToken);
                try
                {
                    EnsureModuleInitializers(generation, linkedModule, context, cancellationToken);
                    return _interpreter.Execute(linkedModule, linkedName, args, context);
                }
                catch (OperationCanceledException cancelled) when (IsHostCancellation(cancelled, cancellationToken))
                {
                    throw HostCancellation(cancelled, cancellationToken);
                }
                finally
                {
                    context.Dispose();
                }
            }
        }

        throw new InvalidOperationException($"Function '{functionName}' not found in generation {generation.Id}");
    }

    public Task<T> InvokeAsync<T>(string moduleName, string functionName, params object[] args) =>
        InvokeCoreAsync<T>(moduleName, functionName, args, CancellationToken.None);

    /// <summary>
    /// Like <see cref="InvokeAsync{T}(string, string, object[])"/>, cancelled by <paramref name="cancellationToken"/>.
    /// A cancellation throws an <see cref="OperationCanceledException"/> carrying that token; one during module
    /// initialization makes the generation unusable (<see cref="IsReusable"/>).
    /// </summary>
    public Task<T> InvokeAsync<T>(string moduleName, string functionName, CancellationToken cancellationToken,
        params object[] args) =>
        InvokeCoreAsync<T>(moduleName, functionName, args, cancellationToken);

    private static bool IsHostCancellation(OperationCanceledException cancelled, CancellationToken host) =>
        host.IsCancellationRequested && cancelled.CancellationToken != host;

    // The VM sees a token linked with the timeout; the host is told about its own.
    private static OperationCanceledException HostCancellation(OperationCanceledException cancelled, CancellationToken host) =>
        new(cancelled.Message, cancelled, host);

    private async Task<T> InvokeCoreAsync<T>(string moduleName, string functionName, object[] args,
        CancellationToken cancellationToken)
    {
        if (args != null && args.Any(argument => argument is CancellationToken))
            throw new ArgumentException(
                "A CancellationToken cannot be a script argument; pass it before them: " +
                "InvokeAsync<T>(module, function, cancellationToken, args).", nameof(args));
        cancellationToken.ThrowIfCancellationRequested();
        TsValue[] tsArgs;
        try
        {
            tsArgs = TypeSharp.Interop.Marshalling.Marshaller.FromManagedArray(args,
                args.Select(a => a?.GetType() ?? typeof(object)).ToArray());
        }
        catch (TsThrownException thrown)
        {
            // A cyclic or too deeply nested host argument surfaces like any uncaught script error.
            throw TypeSharpScriptException.From(thrown);
        }

        using var lease = AcquireGeneration()
            ?? throw new InvalidOperationException("No active generation");
        ThrowIfInitializationFailed(lease.Generation);
        if (!lease.Generation.Modules.TryGetValue(moduleName, out var module))
        {
            module = await ImportAsync(moduleName);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var linkedName = ResolveLinkedEntryPoint(lease.Generation, module, functionName);
        var linkedModule = GetInstalledLinkedModule(lease.Generation);
        var context = _interpreter.CreateContext(lease.Generation.ModuleGlobals, cancellationToken);
        try
        {
            EnsureModuleInitializers(lease.Generation, linkedModule, context, cancellationToken);
            var result = _interpreter.Execute(linkedModule, linkedName, tsArgs, context);
            object? managed;
            try
            {
                managed = await TypeSharp.Interop.Marshalling.Marshaller
                    .ToManagedAsync(result ?? TsValue.Null, typeof(T), context.CancellationToken)
                    .ConfigureAwait(false);
            }
            catch (TsThrownException thrown)
            {
                // A rejected script promise surfaces like a synchronous uncaught throw.
                throw TypeSharpScriptException.From(thrown);
            }
            return (T)(managed ?? default(T)!);
        }
        catch (OperationCanceledException cancelled) when (IsHostCancellation(cancelled, cancellationToken))
        {
            throw HostCancellation(cancelled, cancellationToken);
        }
        finally
        {
            context.Dispose();
        }
    }

    public TsValue? Invoke(string functionName, TsValue[]? args = null)
    {
        return InvokeWithLease(functionName, args);
    }

    /// <summary>
    /// Like <see cref="Invoke(string, TsValue[])"/>, cancelled by <paramref name="cancellationToken"/>.
    /// A cancellation throws an <see cref="OperationCanceledException"/> carrying that token. A returned promise
    /// that is still pending is no longer covered.
    /// </summary>
    public TsValue? Invoke(string functionName, TsValue[]? args, CancellationToken cancellationToken) =>
        InvokeWithLease(functionName, args, cancellationToken);

    /// <summary>
    /// False once the initialization of the active generation failed or was interrupted: every further call into it
    /// throws <see cref="TypeSharpModuleInitializationException"/>. Discard the runtime; with hot reload, publishing
    /// a new generation from changed sources, or rolling back to one that did not fail, makes it true again.
    /// </summary>
    public bool IsReusable => InitializationFailure == null;

    /// <summary>The exception that made the active generation unusable, the one the failing call received; otherwise null.</summary>
    public Exception? InitializationFailure =>
        Volatile.Read(ref _activeGeneration) is { } active && _failedInitializations.TryGetValue(active, out var failed)
            ? failed.Cause : null;

    private void EnsureModuleInitializers(RuntimeGeneration generation, BytecodeModule linkedModule,
        TypeSharp.VM.Interpreter.ExecutionContext context, CancellationToken hostToken)
    {
        // Another thread may be initializing; the wait answers to the timeout and the token of this call.
        while (!Monitor.TryEnter(generation.ModuleStateLock, 20))
            context.CheckCancellation();
        try
        {
            ThrowIfInitializationFailed(generation);

            // Dependency order (imported modules first) comes from the linked
            // image; initialisers it does not list run afterwards, ordinally.
            var ordered = linkedModule.ModuleInitOrder ?? Array.Empty<string>();
            var orderedSet = new HashSet<string>(ordered, StringComparer.Ordinal);
            var initializers = ordered.Where(linkedModule.FunctionIndex.ContainsKey)
                .Concat(linkedModule.FunctionIndex.Keys
                    .Where(name => name.StartsWith("$module_init_", StringComparison.Ordinal) && !orderedSet.Contains(name))
                    .OrderBy(name => name, StringComparer.Ordinal))
                .ToList();
            // Cancelled before anything ran: nothing failed.
            if (initializers.Any(name => !generation.InitializedModules.Contains(name)))
                context.CheckCancellation();
            foreach (var functionName in initializers)
            {
                bool pending = generation.InitializedModules.Add(functionName);
                context.InitializedModules.Add(functionName);
                if (!pending)
                    continue;
                try
                {
                    _interpreter.Execute(linkedModule, functionName, null, context);
                }
                catch (Exception failure)
                {
                    var cause = failure is OperationCanceledException cancelled && IsHostCancellation(cancelled, hostToken)
                        ? HostCancellation(cancelled, hostToken)
                        : failure;
                    _failedInitializations.GetValue(generation, _ => new FailedInitialization(functionName, cause));
                    if (ReferenceEquals(cause, failure))
                        throw;
                    throw cause;
                }
                // A host function may have swallowed the failure of a nested call that ran later initializers.
                ThrowIfInitializationFailed(generation);
            }
        }
        finally
        {
            Monitor.Exit(generation.ModuleStateLock);
        }
    }

    // RT-114: the generations whose initialization failed or was interrupted. Running it again would repeat
    // its effects, and calling into the generation would read globals that were never assigned.
    private readonly ConditionalWeakTable<RuntimeGeneration, FailedInitialization> _failedInitializations = new();

    private sealed record FailedInitialization(string Initializer, Exception Cause);

    private bool HasFailedInitialization(RuntimeGeneration generation) =>
        _failedInitializations.TryGetValue(generation, out _);

    private void ThrowIfInitializationFailed(RuntimeGeneration generation)
    {
        if (_failedInitializations.TryGetValue(generation, out var failed))
            throw new TypeSharpModuleInitializationException(failed.Initializer, generation.Id, failed.Cause);
    }

    private sealed class Uint8LengthGenerationIdentity
    {
        internal object Token { get; } = new();
        internal ConditionalWeakTable<TsModule, object[]> Registrations { get; } = new();
    }

    private static readonly ConditionalWeakTable<RuntimeGeneration, Uint8LengthGenerationIdentity>
        Uint8LengthGenerationIdentities = new();

    private static readonly ConditionalWeakTable<RuntimeGeneration, Uint8LengthGenerationIdentity>
        Uint8SlotGenerationIdentities = new();

    // Tagged generations install one immutable execution image. Explicit links
    // still make new images, and non-tagged generations retain legacy behavior.
    private readonly ConditionalWeakTable<RuntimeGeneration, BytecodeModule> _linkedTemplateImages = new();

    internal BytecodeModule GetInstalledLinkedModule(RuntimeGeneration generation)
    {
        if (_linkedTemplateImages.TryGetValue(generation, out var installed)) return installed;
        var linked = CreateLinkedModule(generation, _callReservedNames, _valueReservedNames);
        return BytecodeVerifier.GetExtensions(linked).Template
            ? _linkedTemplateImages.GetValue(generation, _ => linked)
            : linked;
    }

    internal static BytecodeModule CreateLinkedModule(
        RuntimeGeneration generation,
        IReadOnlySet<string> callReservedNames,
        IReadOnlySet<string> valueReservedNames)
    {
        var functions = new List<BytecodeFunction>();
        var mathSites = new List<MathHookSite>();
        var numberSites = new List<NumberCallSite>();
        var stringSites = new List<StringCallSite>();
        var taggedGroups = new List<TaggedGroup>();
        var taggedSelections = new List<TaggedSelection>();
        var taggedLoads = new List<TaggedLoad>();
        var declaredRows = new List<DeclaredClassRow>();
        var lineageTables = new List<ClassLineage>();
        var dotGroups = new List<TaggedGroup>();
        var dotSites = new List<TypedDotSite>();
        var dotLoads = new List<TaggedLoad>();
        var lengthGroups = new List<Uint8LengthGroup>();
        var lengthDeclarations = new List<Uint8LengthDeclaration>();
        var lengthSites = new List<Uint8LengthSite>();
        var lengthRegistrations = new List<object>();
        Uint8LengthGenerationIdentity? lengthIdentity = null;
        var slotGroups = new List<Uint8LengthGroup>();
        var slotDeclarations = new List<Uint8SlotDeclaration>();
        var slotSites = new List<Uint8SlotSite>();
        var slotRegistrations = new List<object>();
        Uint8LengthGenerationIdentity? slotIdentity = null;
        DuplicateClassValidator.Validate(generation.Modules.Values.Select(
            module => new DuplicateClassValidator.ModuleImage(module.Name, module.FilePath, module.Bytecode)));
        var duplicateFunctionNames = FindDuplicateFunctionNames(generation.Modules.Values);
        if (duplicateFunctionNames.Any(OrdinaryErrorConstruction.IsPrivateConstructor))
            throw new InvalidOperationException("Duplicate private Error subclass constructor in linked source images");
        ThrowOnLinkedNameCollision(generation, duplicateFunctionNames);
        var initializersByModule = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var module in generation.Modules.Values)
        {
            var renameMap = BuildPrivateFunctionRenameMap(module, duplicateFunctionNames);
            var original = module.Bytecode;
            if (original.ClassLineage is { } ownLineage) lineageTables.Add(ownLineage);
            int declaredBase = declaredRows.Count;
            int[]? destination = null;
            if (original.MathHookSites.Count != 0 || original.NumberCallSites.Count != 0 ||
                original.StringCallSites.Count != 0 || original.TaggedReferences != null || original.Uint8LengthOrigins != null || original.Uint8SlotOrigins != null || original.TypedDotTags != null || original.DeclaredClasses != null)
            {
                BytecodeVerifier.Verify(original);
                destination = new int[original.Functions.Length];
            }
            for (int i = 0; i < original.Functions.Length; i++)
            {
                var function = original.Functions[i];
                var clone = CloneLinkedFunction(function, renameMap, callReservedNames, valueReservedNames,
                    duplicateFunctionNames);
                if (function.Name.StartsWith("$module_init_", StringComparison.Ordinal))
                {
                    if (!initializersByModule.TryGetValue(module.Name, out var moduleInitializers))
                        initializersByModule[module.Name] = moduleInitializers = new List<string>();
                    moduleInitializers.Add(clone.Name);
                }
                if (original.DeclaredClasses != null && declaredBase != 0)
                {
                    var code = clone.Instructions;
                    for (int at = 0; at < code.Length; at += OpcodeFormats.InstructionSize(code[at]))
                        if (BytecodeVerifier.IsDeclaredClassOpcode(code[at]))
                        {
                            var operand = code.AsSpan(at + 1, 4);
                            BinaryPrimitives.WriteInt32LittleEndian(operand,
                                checked(BinaryPrimitives.ReadInt32LittleEndian(operand) + declaredBase));
                        }
                }
                if (destination != null) destination[i] = functions.Count;
                functions.Add(clone);
            }

            if (destination == null) continue;
            int Translate(int ordinal)
            {
                if (ordinal < 0) return ordinal;
                var before = original.Functions[ordinal];
                var clone = functions[destination[ordinal]];
                // Name is checked only after the module-local exact clone is
                // selected; it is not an association key for this mapping.
                string expected = renameMap.TryGetValue(before.Name, out var renamed) ? renamed : before.Name;
                if (clone.Name != expected)
                    throw new BytecodeVerificationException("Inconsistent linked function identity");
                return destination[ordinal];
            }

            if (original.DeclaredClasses is { } ownRows)
            {
                string prefix = $"$module_{ToLinkSafeName(module.Name)}_";
                // Source modules own one full function interval. Its
                // destination is derived from this unit's clone array.
                int start = destination[0];
                for (int offset = 1; offset < destination.Length; offset++)
                    if (destination[offset] != start + offset)
                        throw new BytecodeVerificationException("Noncontiguous linked declared class origin");
                foreach (var row in ownRows)
                {
                    if (row.Start != 0 || row.Count != original.Functions.Length)
                        throw new BytecodeVerificationException("Invalid unlinked declared class origin");
                    int ctor = Translate(row.CtorOrdinal);
                    if (ctor != -1)
                    {
                        string ordinary = row.DisplayName + "::.ctor";
                        if (original.Functions[row.CtorOrdinal].Name != ordinary ||
                            (functions[ctor].Name != ordinary && functions[ctor].Name != prefix + ordinary))
                            throw new BytecodeVerificationException("Invalid linked declared constructor identity");
                    }
                    declaredRows.Add(new(start, row.Count, row.DisplayName, ctor));
                }
            }

            foreach (var site in original.MathHookSites)
            {
                int alloc = Translate(site.AllocationFunction);
                int offset = site.OpcodeOffset;
                int size = OpcodeFormats.InstructionSize(Opcodes.NewObject);
                if (!original.Functions[site.AllocationFunction].Instructions.AsSpan(offset, size)
                    .SequenceEqual(functions[alloc].Instructions.AsSpan(offset, size)))
                    throw new BytecodeVerificationException("Inconsistent linked Math hook allocation");
                mathSites.Add(new MathHookSite(alloc, offset, Translate(site.ValueOfFunction),
                    Translate(site.ToStringFunction), site.Owner));
            }
            foreach (var site in original.NumberCallSites)
            {
                int ordinal = Translate(site.FunctionOrdinal);
                var before = original.Functions[site.FunctionOrdinal];
                var clone = functions[ordinal];
                int size = BytecodeVerifier.ValidateNumberSiteInstruction(clone, site);
                if (!before.Instructions.AsSpan(site.OpcodeOffset, size)
                    .SequenceEqual(clone.Instructions.AsSpan(site.OpcodeOffset, size)))
                    throw new BytecodeVerificationException("Inconsistent linked Number site instruction");
                numberSites.Add(site with { FunctionOrdinal = ordinal });
            }
            foreach (var site in original.StringCallSites)
            {
                int ordinal = Translate(site.FunctionOrdinal);
                var before = original.Functions[site.FunctionOrdinal];
                var clone = functions[ordinal];
                int size = BytecodeVerifier.ValidateStringSiteInstruction(before, site);
                BytecodeVerifier.ValidateStringSiteInstruction(clone, site);
                if (!before.Instructions.AsSpan(site.OpcodeOffset, size)
                    .SequenceEqual(clone.Instructions.AsSpan(site.OpcodeOffset, size)))
                    throw new BytecodeVerificationException("Inconsistent linked String site instruction");
                stringSites.Add(site with { FunctionOrdinal = ordinal });
            }
            if (original.TypedDotTags is { } dot)
            {
                string prefix = $"$module_{ToLinkSafeName(module.Name)}_";
                foreach (var group in dot.Groups)
                {
                    if (group.LinkPrefix.Length != 0)
                        throw new BytecodeVerificationException("Cannot install an already linked typed dot image as a source module");
                    dotGroups.Add(group with { Start = Translate(group.Start), LinkPrefix = prefix });
                }
                TaggedLocation Relocate(TaggedLocation location) => location with { Function = Translate(location.Function) };
                void CheckClone(TaggedLocation location)
                {
                    var sourceCode = original.Functions[location.Function].Instructions;
                    var cloneCode = functions[Translate(location.Function)].Instructions;
                    int size = OpcodeFormats.InstructionSize(sourceCode[location.Offset]);
                    if (!sourceCode.AsSpan(location.Offset, size).SequenceEqual(cloneCode.AsSpan(location.Offset, size)))
                        throw new BytecodeVerificationException("Inconsistent linked typed dot instruction");
                }
                foreach (var row in dot.Sites)
                {
                    CheckClone(row.Resolve);
                    CheckClone(new(row.Resolve.Function, row.InvokeOffset));
                    dotSites.Add(row with { Resolve = Relocate(row.Resolve), Target = Translate(row.Target) });
                }
                foreach (var row in dot.Loads) dotLoads.Add(new(Relocate(row.Site), Translate(row.Target)));
            }
            if (original.TaggedReferences is { } tagged)
            {
                string linkPrefix = $"$module_{ToLinkSafeName(module.Name)}_";
                foreach (var group in tagged.Groups)
                {
                    // Source and deserialized single modules use an empty
                    // prefix, then linkage owns the exact clone range.
                    if (group.LinkPrefix.Length != 0)
                        throw new BytecodeVerificationException("Cannot install an already linked tagged-proof generation as a source module");
                    taggedGroups.Add(group with { Start = Translate(group.Start), LinkPrefix = linkPrefix });
                }
                TaggedLocation Relocate(TaggedLocation location) => location with { Function = Translate(location.Function) };
                foreach (var row in tagged.Selections)
                    taggedSelections.Add(new(Relocate(row.Site), Relocate(row.Allocation),
                        row.Members.Select(member => member with { Function = Translate(member.Function) }).ToArray()));
                foreach (var row in tagged.Loads)
                    taggedLoads.Add(new(Relocate(row.Site), Translate(row.Target)));
            }
            if (original.Uint8LengthOrigins is { } origins)
            {
                lengthIdentity ??= Uint8LengthGenerationIdentities.GetValue(generation, _ => new());
                var registration = lengthIdentity.Registrations.GetValue(module,
                    _ => origins.Groups.Select(_ => new object()).ToArray());
                var groupStart = lengthGroups.Count;
                var declarationStart = lengthDeclarations.Count;
                string prefix = ToLinkSafeName(module.Name);
                for (int g = 0; g < origins.Groups.Count; g++)
                {
                    var group = origins.Groups[g];
                    if (group.LinkPrefix.Length != 0)
                        throw new BytecodeVerificationException("Expected original Uint8Array accessor lineage");
                    lengthGroups.Add(group with { FunctionStart = Translate(group.FunctionStart), LinkPrefix = prefix });
                    lengthRegistrations.Add(registration[g]);
                }
                foreach (var row in origins.Declarations)
                {
                    int getter = Translate(row.Getter);
                    lengthDeclarations.Add(row with
                    {
                        Group = groupStart + row.Group,
                        Base = row.Base < 0 ? row.Base : declarationStart + row.Base,
                        Getter = getter,
                        Mangled = getter >= 0 && original.Functions[row.Getter].Name != functions[getter].Name
                    });
                }
                foreach (var row in origins.Sites)
                {
                    int alloc = Translate(row.Function);
                    int size = OpcodeFormats.InstructionSize(Opcodes.NewObject);
                    if (!original.Functions[row.Function].Instructions.AsSpan(row.Offset, size)
                        .SequenceEqual(functions[alloc].Instructions.AsSpan(row.Offset, size)))
                        throw new BytecodeVerificationException("Inconsistent linked Uint8Array allocation");
                    lengthSites.Add(row with
                    {
                        Function = alloc,
                        Declaration = declarationStart + row.Declaration,
                        Getter = Translate(row.Getter)
                    });
                }
            }
            if (original.Uint8SlotOrigins is { Tables: var slots })
            {
                slotIdentity ??= Uint8SlotGenerationIdentities.GetValue(generation, _ => new());
                var registration = slotIdentity.Registrations.GetValue(module, _ => slots.Groups.Select(_ => new object()).ToArray());
                int groupStart = slotGroups.Count, declarationStart = slotDeclarations.Count;
                string prefix = ToLinkSafeName(module.Name);
                for (int g = 0; g < slots.Groups.Count; g++)
                {
                    var group = slots.Groups[g];
                    if (group.LinkPrefix.Length != 0)
                        throw new BytecodeVerificationException("Expected original Uint8Array operand lineage");
                    slotGroups.Add(group with { FunctionStart = Translate(group.FunctionStart), LinkPrefix = prefix });
                    slotRegistrations.Add(registration[g]);
                }
                foreach (var row in slots.Declarations)
                {
                    int value = Translate(row.ValueOf), text = Translate(row.Text);
                    byte mangled = (byte)((value >= 0 && original.Functions[row.ValueOf].Name != functions[value].Name ? 1 : 0) |
                        (text >= 0 && original.Functions[row.Text].Name != functions[text].Name ? 2 : 0));
                    slotDeclarations.Add(row with
                    {
                        Group = groupStart + row.Group,
                        Base = row.Base < 0 ? row.Base : declarationStart + row.Base,
                        ValueOf = value,
                        Text = text,
                        Mangled = mangled
                    });
                }
                foreach (var row in slots.Sites)
                {
                    int alloc = Translate(row.Function);
                    int size = OpcodeFormats.InstructionSize(Opcodes.NewObject);
                    if (!original.Functions[row.Function].Instructions.AsSpan(row.Offset, size)
                        .SequenceEqual(functions[alloc].Instructions.AsSpan(row.Offset, size)))
                        throw new BytecodeVerificationException("Inconsistent linked Uint8Array operand allocation");
                    slotSites.Add(row with { Function = alloc, Declaration = declarationStart + row.Declaration });
                }
            }
        }

        var linked = new BytecodeModule($"generation-{generation.Id}", functions.ToArray(), mathSites, numberSites, stringSites,
            lengthSites.Count == 0 ? null : lengthGroups, lengthDeclarations, lengthSites,
            slotSites.Count == 0 ? null : new(slotGroups, slotDeclarations, slotSites));
        if (taggedSelections.Count != 0 || taggedLoads.Count != 0)
            linked.TaggedReferences = new(taggedGroups, taggedSelections, taggedLoads);
        if (dotSites.Count != 0) linked.TypedDotTags = new(dotGroups, dotSites, dotLoads);
        if (declaredRows.Count != 0) linked.SetDeclaredClasses(declaredRows);
        // Rebuilt from the generation on every link, so a hot reload that changes a base
        // class replaces (never unions with) the stale rows of the module it replaced.
        if (lineageTables.Count != 0) linked.ClassLineage = ClassLineage.Merge(lineageTables);
        linked.ModuleInitOrder = BuildInitializerOrder(generation.ModuleInitOrder, initializersByModule);
        BytecodeVerifier.Verify(linked);
        linked.Uint8LengthOrigins?.AttachLinked(lengthIdentity!.Token, lengthRegistrations);
        linked.Uint8SlotOrigins?.AttachLinked(slotIdentity!.Token, slotRegistrations);
        return linked;
    }

    // Initialiser names of the linked image in dependency order. Each module's
    // initialiser name is taken from its own bytecode; modules the generation
    // has no order for come last, in ordinal order of their initialiser name.
    private static List<string> BuildInitializerOrder(
        IReadOnlyList<string> moduleOrder,
        IReadOnlyDictionary<string, List<string>> initializersByModule)
    {
        var order = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var moduleId in moduleOrder)
        {
            if (!initializersByModule.TryGetValue(moduleId, out var names))
                continue;
            foreach (var name in names)
                if (seen.Add(name))
                    order.Add(name);
        }
        order.AddRange(initializersByModule.Values.SelectMany(names => names)
            .Where(name => !seen.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal));
        return order;
    }

    internal static HashSet<string> FindDuplicateFunctionNames(IEnumerable<TsModule> modules)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            foreach (var function in module.Bytecode.Functions)
            {
                counts.TryGetValue(function.Name, out var count);
                counts[function.Name] = count + 1;
            }
        }

        return counts
            .Where(pair => pair.Value > 1)
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.Ordinal);
    }

    // RT-47: `$module_<prefix>_<name>` is not a unique join: module `a` function `b_c` and module `a_b` function `c`
    // both become `$module_a_b_c`. Report that precisely instead of the verifier's 'duplicate function name'.
    private static void ThrowOnLinkedNameCollision(RuntimeGeneration generation, IReadOnlySet<string> duplicateFunctionNames)
    {
        var producers = new Dictionary<string, (string Module, string Function)>(StringComparer.Ordinal);
        foreach (var module in generation.Modules.Values)
        {
            var renameMap = BuildPrivateFunctionRenameMap(module, duplicateFunctionNames);
            foreach (var function in module.Bytecode.Functions)
            {
                var linkedName = renameMap.TryGetValue(function.Name, out var renamed) ? renamed : function.Name;
                if (producers.TryGetValue(linkedName, out var other))
                    throw new InvalidOperationException(
                        $"Linked function name '{linkedName}' is produced by '{other.Function}' in module '{other.Module}' " +
                        $"and by '{function.Name}' in module '{module.Name}'; rename one of the functions or modules.");
                producers[linkedName] = (module.Name, function.Name);
            }
        }
    }

    internal static Dictionary<string, string> BuildPrivateFunctionRenameMap(
        TsModule module,
        IReadOnlySet<string> duplicateFunctionNames)
    {
        var prefix = ToLinkSafeName(module.Name);
        return module.Bytecode.Functions
            .Where(function => ShouldRenameLinkedFunction(function.Name, duplicateFunctionNames))
            .ToDictionary(
                function => function.Name,
                function => $"$module_{prefix}_{function.Name}",
                StringComparer.Ordinal);
    }

    // Resuelve el nombre que una función de un módulo tiene en el módulo
    // enlazado (§2.2): si está duplicada en la generación, el nombre
    // renombrado propio de ese módulo; si no, el nombre plano. Usa las
    // mismas funciones que CreateLinkedModule, así que la coherencia con
    // el enlazado es estructural, no por duplicación de lógica.
    // Suposición de pertenencia (M2; Q8): el módulo debe pertenecer a la
    // generación; si no pertenece (camino ImportAsync, §6.9), el nombre
    // devuelto puede no existir en el enlazado y la ejecución fallará
    // como hoy. No se comprueba la pertenencia aquí (fuera de alcance:
    // no se rediseña ImportAsync en este ciclo).
    internal static string ResolveLinkedEntryPoint(
        RuntimeGeneration generation, TsModule module, string functionName)
    {
        if (!module.Bytecode.FunctionIndex.ContainsKey(functionName))
        {
            throw new InvalidOperationException(
                $"Function '{functionName}' not found in module '{module.Name}'");
        }

        var duplicateFunctionNames = FindDuplicateFunctionNames(generation.Modules.Values);
        var renameMap = BuildPrivateFunctionRenameMap(module, duplicateFunctionNames);
        return renameMap.TryGetValue(functionName, out var renamed) ? renamed : functionName;
    }

    internal static bool ShouldRenameLinkedFunction(string functionName, IReadOnlySet<string> duplicateFunctionNames)
    {
        if (functionName.StartsWith("$lambda_", StringComparison.Ordinal) ||
            functionName.StartsWith("$local_", StringComparison.Ordinal))
        {
            return true;
        }

        return duplicateFunctionNames.Contains(functionName);
    }

    internal static BytecodeFunction CloneLinkedFunction(
        BytecodeFunction function,
        IReadOnlyDictionary<string, string> renameMap,
        IReadOnlySet<string> callReservedNames,
        IReadOnlySet<string> valueReservedNames,
        IReadOnlySet<string>? duplicateFunctionNames = null)
    {
        var name = renameMap.TryGetValue(function.Name, out var renamed)
            ? renamed
            : function.Name;

        // El arreglo parchea el bytecode clonado; nunca se toca el del
        // módulo fuente (§3.5): el byte[] se clona y la tabla se copia.
        var instructions = function.Instructions.ToArray();
        var stringConstants = function.StringConstants.ToList();
        PatchFunctionReferenceOperandsCore(
            function.Name, instructions, stringConstants,
            renameMap, callReservedNames, valueReservedNames, duplicateFunctionNames);

        return new BytecodeFunction(
            name,
            instructions,
            function.ParameterCount,
            function.LocalCount,
            function.IsAsync,
            stringConstants.ToArray(),
            function.IntegerConstants,
            function.DoubleConstants,
            function.DecimalConstants,
            function.OperandStackCapacity,
            function.IsGenerator,
            function.RestParameterIndex);
    }

    // Reescribe SOLO los operandos-índice de Call / LoadFunc / MakeClosure
    // cuyo nombre esté en el mapa de renombrado de este módulo y no esté
    // reservado para ese opcode (§3.3). El resto de la tabla de
    // constantes queda intacto: los índices originales nunca se
    // reescriben, los nombres renombrados se añaden al final (§3.4).
    // Pase (a): recoger los operandos a parchear. Pase (b): añadir los
    // nombres renombrados al final de la tabla. Pase (c): parchear solo
    // las posiciones recogidas.
    private static void PatchFunctionReferenceOperands(
        string functionName,
        byte[] instructions,
        List<string> stringConstants,
        IReadOnlyDictionary<string, string> renameMap,
        IReadOnlySet<string> callReservedNames,
        IReadOnlySet<string> valueReservedNames) =>
        PatchFunctionReferenceOperandsCore(functionName, instructions, stringConstants,
            renameMap, callReservedNames, valueReservedNames, null);

    private static void PatchFunctionReferenceOperandsCore(
        string functionName,
        byte[] instructions,
        List<string> stringConstants,
        IReadOnlyDictionary<string, string> renameMap,
        IReadOnlySet<string> callReservedNames,
        IReadOnlySet<string> valueReservedNames,
        IReadOnlySet<string>? duplicateFunctionNames)
    {
        // Pase (a): recoger (offset, índice original, nombre renombrado).
        // La lectura de nombres se hace siempre sobre los índices
        // originales y antes de modificar nada.
        var patches = new List<(int Offset, int OriginalIndex, string RenamedName)>();
        var ip = 0;
        while (ip < instructions.Length)
        {
            var opcode = instructions[ip];
            if (!OpcodeFormats.TryGet(opcode, out var format))
            {
                throw new InvalidOperationException(
                    $"Unknown opcode 0x{opcode:X2} at offset {ip} while linking function '{functionName}'");
            }

            if (opcode is Opcodes.Call or Opcodes.LoadFunc or Opcodes.MakeClosure or Opcodes.CheckTemplateReceiver or Opcodes.CallTemplateMethod)
            {
                // El índice de cadena es el PRIMER Int32 del operando;
                // el segundo Int32 (nº de args / nº de capturas) no se toca.
                var index = BinaryPrimitives.ReadInt32LittleEndian(instructions.AsSpan(ip + 1));
                if (opcode == Opcodes.CheckTemplateReceiver && index == -1)
                {
                    ip += OpcodeFormats.InstructionSize(opcode);
                    continue;
                }
                var name = stringConstants[index];
                var reserved = opcode == Opcodes.Call ? callReservedNames : valueReservedNames;
                // A function declared in another module is addressed by its
                // module-qualified operand. Resolve it to the exporter's linked
                // name: the module-private name when several modules declare it,
                // the plain name otherwise (and for reserved builtin/host names).
                if (opcode is Opcodes.Call or Opcodes.LoadFunc or Opcodes.MakeClosure &&
                    ImportedFunctionOperand.TryParse(name, out var ownerModule, out var plainName))
                {
                    var resolved = !reserved.Contains(plainName) && duplicateFunctionNames != null &&
                        duplicateFunctionNames.Contains(plainName)
                        ? $"$module_{ToLinkSafeName(ownerModule)}_{plainName}"
                        : plainName;
                    patches.Add((ip + 1, index, resolved));
                    ip += OpcodeFormats.InstructionSize(opcode);
                    continue;
                }
                // The constructor inside a spread `super(...)` operand follows the rename of its function.
                if (opcode == Opcodes.Call && MethodOperand.TryParseSpreadSuper(name, out var constructor))
                {
                    if (renameMap.TryGetValue(constructor, out var linked) && !reserved.Contains(constructor))
                        patches.Add((ip + 1, index, MethodOperand.SpreadSuper(linked)));
                    ip += OpcodeFormats.InstructionSize(opcode);
                    continue;
                }
                bool reservedNativeLoad = opcode == Opcodes.LoadFunc &&
                    (name == BytecodeModule.NativeStringValueOperand || name == BytecodeModule.NativeBigIntValueOperand ||
                     BytecodeModule.IsNativeDateStaticOperand(name));
                // Do not launder a misplaced allocation operand into an executable
                // target through private-name rewriting; the verifier rejects it.
                if (name != BytecodeModule.StringObjectLiteralOperand &&
                    renameMap.TryGetValue(name, out var renamed) &&
                    (opcode is Opcodes.CallTemplateMethod or Opcodes.CheckTemplateReceiver || name == "BigInt" || !reserved.Contains(name)) && !reservedNativeLoad)
                {
                    patches.Add((ip + 1, index, renamed));
                }
            }

            ip += OpcodeFormats.InstructionSize(opcode);
        }

        // Pase (b): añadir los nombres renombrados distintos al final de
        // la tabla (reutilizando el índice si el nombre ya existe como
        // literal) y construir índice original -> índice nuevo.
        var remap = new Dictionary<int, int>();
        foreach (var patch in patches)
        {
            if (remap.ContainsKey(patch.OriginalIndex))
            {
                continue;
            }

            var existing = stringConstants.IndexOf(patch.RenamedName);
            if (existing < 0)
            {
                existing = stringConstants.Count;
                stringConstants.Add(patch.RenamedName);
            }

            remap[patch.OriginalIndex] = existing;
        }

        // Pase (c): parchear solo las posiciones recogidas.
        foreach (var patch in patches)
        {
            BinaryPrimitives.WriteInt32LittleEndian(
                instructions.AsSpan(patch.Offset), remap[patch.OriginalIndex]);
        }
    }

    // RT-47: injective. Letters, digits and '_' stay as they are; any other UTF-16 unit becomes `_X<HEX>_`, and a raw
    // `_` followed by `X` becomes `_X5F_`, so every `_X` in the output starts an escape and decoding is left to right.
    // Names made of [A-Za-z0-9_] without `_X` keep their old spelling; "" is `_X_` (it used to collide with "module").
    // The output stays inside [letters/digits/_], which the Uint8 length/slot origin and tagged-template link prefixes require.
    internal static string ToLinkSafeName(string value)
    {
        if (value.Length == 0) return "_X_";
        System.Text.StringBuilder? sb = null;
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            bool escape = ch == '_' ? i + 1 < value.Length && value[i + 1] == 'X'
                                    : !char.IsLetterOrDigit(ch);
            if (!escape)
            {
                sb?.Append(ch);
                continue;
            }
            sb ??= new System.Text.StringBuilder(value.Length + 8).Append(value, 0, i);
            sb.Append("_X").Append(((int)ch).ToString("X", System.Globalization.CultureInfo.InvariantCulture)).Append('_');
        }
        return sb?.ToString() ?? value;
    }

    public async Task<TsModule> ImportAsync(string moduleName)
    {
        var module = _moduleManager.Registry.GetModule(moduleName);
        if (module != null) return module;

        var files = _moduleManager.Registry.Modules.Values
            .Select(m => m.FilePath)
            .Concat(Directory.GetFiles(".", "*.ts", SearchOption.AllDirectories))
            .Where(TypeScriptCompilation.IsExecutableTypeScriptFile)
            .Distinct();

        foreach (var file in files)
        {
            if (Path.GetFileNameWithoutExtension(file) == moduleName ||
                file.Replace("\\", "/").EndsWith($"{moduleName}.ts"))
            {
                return await _moduleManager.LoadModuleAsync(file);
            }
        }

        throw new InvalidOperationException($"Module '{moduleName}' not found");
    }

    public void WatchDirectory(string path)
    {
        if (_hotReloadManager == null)
            throw new InvalidOperationException("Hot reload not enabled");

        var fullPath = Path.GetFullPath(path);
        if (!Directory.Exists(fullPath))
            throw new DirectoryNotFoundException(fullPath);
        if (_fileWatchers.Any(w => string.Equals(w.Path, fullPath, StringComparison.OrdinalIgnoreCase)))
            return;

        var watcher = new FileSystemWatcher(fullPath, "*.ts")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            IncludeSubdirectories = true,
            EnableRaisingEvents = true
        };
        watcher.Changed += OnFileChanged;
        watcher.Created += OnFileChanged;
        watcher.Renamed += OnFileRenamed;
        _fileWatchers.Add(watcher);
    }

    public async Task<bool> ReloadAsync(string filePath, CancellationToken cancellationToken = default)
    {
        await _reloadLock.WaitAsync();
        try
        {
            if (_hotReloadManager == null || !TypeScriptCompilation.IsExecutableTypeScriptFile(filePath))
                return false;

            string source;
            try
            {
                source = await ReadSourceSafelyAsync(filePath, cancellationToken);
            }
            catch (IOException ex)
            {
                ReloadError?.Invoke(this, new ModuleReloadErrorEventArgs(
                    Path.GetFileNameWithoutExtension(filePath), ex.Message));

                Debug.WriteLine($"[HotReload] Failed to reload {Path.GetFileName(filePath)}: {ex.Message}");
                return false;
            }

            if (!_hotReloadManager.HasChanges(filePath, source))
                return false;

            var previous = Volatile.Read(ref _activeGeneration);
            int genId = NextGenerationId;

            try
            {
                // Candidate is never registered or visible until all gates pass.
                var (compiledReplacement, compiledOrder, rebuilt) = CompileWithRuntimeContext(filePath, genId, previous);
                var existing = previous?.Modules.Values.FirstOrDefault(module =>
                    string.Equals(Path.GetFullPath(module.FilePath), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase));
                var replacement = existing == null
                    ? compiledReplacement
                    : new TsModule(existing.Name, filePath, compiledReplacement.Bytecode, genId);
                var newModules = previous?.Modules.ToDictionary(pair => pair.Key, pair => pair.Value)
                    ?? new Dictionary<string, TsModule>();
                newModules[replacement.Name] = replacement;
                _imageSources.AddOrUpdate(replacement.Bytecode, source);
                var outdated = previous == null
                    ? new List<string>()
                    : await RefreshClassTablesAsync(newModules, replacement.Name, rebuilt, genId, cancellationToken);
                // The full recompile re-derived the dependency order; modules it did not
                // cover keep their previous position after it.
                var candidateOrder = compiledOrder
                    .Concat(previous?.ModuleInitOrder ?? Array.Empty<string>())
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                DuplicateClassValidator.Validate(newModules.Values.Select(
                    module => new DuplicateClassValidator.ModuleImage(module.Name, module.FilePath, module.Bytecode)));
                var unmatched = previous == null
                    ? (Supers: new List<string>(), Constructors: new List<string>(), Pending: "")
                    : await UnmatchedSuperCallsAsync(newModules, cancellationToken);
                var candidate = new RuntimeGeneration(genId, newModules, candidateOrder);

                if (!candidate.Validate())
                    throw new InvalidOperationException("Candidate generation validation failed");
                if (_hotReloadOptions.RunStartupCanary && !candidate.RunStartupTests(_interpreter))
                    throw new InvalidOperationException("Candidate startup canary failed");
                if (_hotReloadOptions.Canary != null && !_hotReloadOptions.Canary(candidate))
                    throw new InvalidOperationException("Candidate canary was rejected");

                // The globals of a generation that failed to initialize are only partly assigned.
                if (previous != null && !HasFailedInitialization(previous))
                {
                    foreach (var migrator in _hotReloadOptions.Migrators)
                    {
                        if (!migrator.CanMigrate(previous, candidate))
                            throw new InvalidOperationException($"Migration rejected by {migrator.GetType().Name}");
                        migrator.Migrate(previous, candidate);
                    }
                }

                PublishGeneration(candidate);
                _hotReloadManager.CommitSourceHash(filePath, source);

                ModuleReloaded?.Invoke(this, new ModuleReloadedEventArgs(
                    replacement.Name, genId));
                foreach (var name in outdated)
                    ReloadError?.Invoke(this, new ModuleReloadErrorEventArgs(name,
                        $"Module '{name}' has pending source changes and its class lineage or member marks differ from " +
                        "the running ones; reload it, until then its classes keep the running ones"));
                foreach (var name in unmatched.Supers.Except(outdated))
                    ReloadError?.Invoke(this, new ModuleReloadErrorEventArgs(name,
                        $"Module '{name}' has 'super' calls that cannot be matched to the running modules while " +
                        $"source changes are pending in {unmatched.Pending}; reload them, until then those calls " +
                        "may not run the method their source names"));
                foreach (var name in unmatched.Constructors.Except(outdated).Except(unmatched.Supers))
                    ReloadError?.Invoke(this, new ModuleReloadErrorEventArgs(name,
                        $"Module '{name}' has class constructors that cannot be matched to the running modules while " +
                        $"source changes are pending in {unmatched.Pending}; reload them, until then `new` may not " +
                        "run the base constructors as their source implies"));

                Debug.WriteLine($"[HotReload] Reloaded {Path.GetFileName(filePath)} (gen {genId})");
                return true;
            }
            catch (Exception ex)
            {
                ReloadError?.Invoke(this, new ModuleReloadErrorEventArgs(
                    Path.GetFileNameWithoutExtension(filePath), ex.Message));

                Debug.WriteLine($"[HotReload] Failed to reload {Path.GetFileName(filePath)}: {ex.Message}");
                return false;
            }
        }
        finally
        {
            _reloadLock.Release();
        }
    }

    // Reload compiles must see the same world the original build saw: host
    // global symbols plus every sibling module, so imports and host calls
    // keep binding after a file changes.
    private (TsModule Module, IReadOnlyList<string> ModuleOrder, IReadOnlyList<CompiledModule> Rebuilt)
        CompileWithRuntimeContext(string filePath, int generationId, RuntimeGeneration? previous)
    {
        var fullPath = Path.GetFullPath(filePath);
        var files = new List<string> { fullPath };
        if (previous != null)
        {
            foreach (var module in previous.Modules.Values)
            {
                var modulePath = Path.GetFullPath(module.FilePath);
                if (!files.Contains(modulePath, StringComparer.OrdinalIgnoreCase))
                    files.Add(modulePath);
            }
        }

        var compilation = CreateCompilation(files);
        var compiled = compilation.Compile();
        if (compilation.Diagnostics.HasErrors)
        {
            var diagnostics = string.Join(Environment.NewLine, compilation.Diagnostics.GetErrors());
            throw new InvalidOperationException($"Compilation failed:{Environment.NewLine}{diagnostics}");
        }

        var target = compiled.Values.FirstOrDefault(module =>
            string.Equals(Path.GetFullPath(module.SourcePath), fullPath, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Reload did not produce a module for '{filePath}'");

        return (new TsModule(target.ModuleId, fullPath, target.Bytecode, generationId), compilation.ModuleOrder.ToArray(),
            compiled.Values.ToArray());
    }

    private TypeScriptCompilation CreateCompilation(IReadOnlyList<string> files,
        IReadOnlyDictionary<string, string>? sources = null)
    {
        var sourceRoot = _configuredSourceRoot
            ?? TypeSharpRuntimeBuilder.DetermineSourceRoot(files, Array.Empty<string>());
        var compilation = new TypeScriptCompilation(sourceRoot, _hostRegistry.CreateGlobalSymbols())
        {
            EmitNullishReceiverGuards = _interpreter.ThrowOnNullishMemberRead,
            Sources = sources,
        };
        foreach (var file in files)
            compilation.AddSourceFile(file);
        return compilation;
    }

    // RT-87: a reload can change what other modules compile to for run-time class lookup: their
    // lineage rows (a base gained an accessor, or a class name no longer lists its base) or their
    // accessor marks (one of their class names became shared with another module, or unique again), or
    // RT-97 their class tables and shared-name method marks (a class name became repeated, or unique
    // again), or how their `super` calls find a method. Such a module is replaced by its recompilation when its source is unchanged; otherwise it
    // is left alone, and its name returned unless only classes the pending edit adds or removes differ.
    private async Task<List<string>> RefreshClassTablesAsync(Dictionary<string, TsModule> modules, string reloaded,
        IReadOnlyList<CompiledModule> rebuilt, int generationId, CancellationToken cancellationToken)
    {
        var outdated = new List<string>();
        foreach (var module in modules.Values.ToArray())
        {
            if (module.Name == reloaded)
                continue;
            var fullPath = Path.GetFullPath(module.FilePath);
            var recompiled = rebuilt.FirstOrDefault(candidate =>
                string.Equals(Path.GetFullPath(candidate.SourcePath), fullPath, StringComparison.OrdinalIgnoreCase));
            if (recompiled == null)
                continue;
            var known = new HashSet<ClassBaseRow>(module.Bytecode.ClassLineage?.Rows ?? []);
            if (known.SetEquals(recompiled.Bytecode.ClassLineage?.Rows ?? []) &&
                ClassAccessors.Marks(module.Bytecode).SetEquals(ClassAccessors.Marks(recompiled.Bytecode)) &&
                !SharedNameMarksDiffer(module.Bytecode, recompiled.Bytecode) &&
                SuperSites(module.Bytecode).SequenceEqual(SuperSites(recompiled.Bytecode)) &&
                Constructors(module.Bytecode).SequenceEqual(Constructors(recompiled.Bytecode)) &&
                VirtualSites(module.Bytecode).SequenceEqual(VirtualSites(recompiled.Bytecode)) &&
                NameReaders(module.Bytecode).SequenceEqual(NameReaders(recompiled.Bytecode)) &&
                !FieldsOverMethodsDiffer(module.Bytecode, recompiled.Bytecode) &&
                module.Bytecode.Methods.Classes.Count == recompiled.Bytecode.Methods.Classes.Count &&
                !module.Bytecode.Methods.Classes.Except(recompiled.Bytecode.Methods.Classes).Any())
                continue;
            var source = await ReadSourceSafelyAsync(module.FilePath, cancellationToken);
            if (_hotReloadManager!.HasChanges(module.FilePath, source))
            {
                if (PendingClassesDiffer(module.Bytecode, recompiled.Bytecode))
                    outdated.Add(module.Name);
            }
            else
            {
                _imageSources.AddOrUpdate(recompiled.Bytecode, source);
                modules[module.Name] = new TsModule(module.Name, module.FilePath, recompiled.Bytecode, generationId);
            }
        }
        return outdated;
    }

    // How the `super` calls of each function find their method, which depends on the whole compilation.
    private static IEnumerable<string> SuperSites(BytecodeModule module) => module.Functions
        .Where(function => function.StringConstants.Any(MethodOperand.IsSuper))
        .Select(function => function.Name + "\0" + string.Join("\0",
            function.StringConstants.Where(MethodOperand.IsSuper).Order(StringComparer.Ordinal)))
        .Order(StringComparer.Ordinal);

    // The typed calls of each function that name a method without a body: a method that gains or
    // loses its body in another module changes them.
    private static IEnumerable<string> VirtualSites(BytecodeModule module) => module.Functions
        .Where(function => function.StringConstants.Any(MethodOperand.IsVirtual))
        .Select(function => function.Name + "\0" + string.Join("\0",
            function.StringConstants.Where(MethodOperand.IsVirtual).Order(StringComparer.Ordinal)))
        .Order(StringComparer.Ordinal);

    // RT-97: the functions whose reads by name give methods: a method added in another module marks more.
    private static IEnumerable<string> NameReaders(BytecodeModule module) => module.Functions
        .Where(function => function.ReadsMethodsByName)
        .Select(function => function.Name)
        .Order(StringComparer.Ordinal);

    // RT-97: the constructors of a module and the base constructors each calls. With the same source
    // they differ only because a class of another module gained, lost or changed its constructor.
    private static IEnumerable<string> Constructors(BytecodeModule module) => module.Functions
        .Where(function => function.Name.EndsWith(ClassMethods.ConstructorSuffix, StringComparison.Ordinal))
        .Select(function => $"{function.Name}\0{function.ParameterCount}\0{function.RestParameterIndex}\0" +
            string.Join("\0", function.StringConstants
                .Where(constant => constant.EndsWith(ClassMethods.ConstructorSuffix, StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)))
        .Order(StringComparer.Ordinal);

    // A class of the module extends one the module does not declare, or a repeated name hides which.
    private static bool InheritsAcrossModules(BytecodeModule module) => module.Methods.Classes.Any(entry =>
        entry.Value == MethodOperand.SharedClass || entry.Value == MethodOperand.DerivedClass &&
        !module.Methods.Classes.ContainsKey(module.ClassLineage?.BaseOf(entry.Key) ?? ""));

    // The module and every module declaring a base, direct or not, of one of its classes.
    private static IEnumerable<string> InheritanceModules(TsModule module, Dictionary<string, TsModule> modules)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var next = new Queue<TsModule>([module]);
        while (next.TryDequeue(out var current))
        {
            if (!found.Add(current.Name))
                continue;
            foreach (var row in current.Bytecode.ClassLineage?.Rows ?? [])
                foreach (var other in modules.Values)
                    if (other.Bytecode.Methods.Classes.ContainsKey(row.Base))
                        next.Enqueue(other);
        }
        return found;
    }

    // RT-97: while a module runs an image of a source other than the one on disk, a reload compiles
    // against a source that is not running. The `super` calls and constructors of a generation are
    // right when compiling the sources its images come from yields them; returns the modules for which
    // that does not hold, all of those with `super` calls or classes inheriting across modules when
    // these sources no longer compile together.
    private async Task<(List<string> Supers, List<string> Constructors, string Pending)> UnmatchedSuperCallsAsync(
        Dictionary<string, TsModule> modules, CancellationToken cancellationToken)
    {
        var supers = new List<string>();
        var constructors = new List<string>();
        var users = modules.Values.Where(module =>
            SuperSites(module.Bytecode).Any() || InheritsAcrossModules(module.Bytecode)).ToArray();
        if (users.Length == 0)
            return (supers, constructors, "");
        var running = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pending = new List<string>();
        foreach (var module in modules.Values)
        {
            if (!_imageSources.TryGetValue(module.Bytecode, out var source))
                continue;
            running[Path.GetFullPath(module.FilePath)] = source;
            if (source != await ReadSourceSafelyAsync(module.FilePath, cancellationToken))
                pending.Add(module.Name);
        }
        if (pending.Count == 0)
            return (supers, constructors, "");
        var compilation = CreateCompilation(
            modules.Values.Select(module => Path.GetFullPath(module.FilePath)).ToArray(), running);
        var compiled = compilation.Compile();
        foreach (var module in users)
        {
            var fullPath = Path.GetFullPath(module.FilePath);
            var expected = compilation.Diagnostics.HasErrors ? null : compiled.Values.FirstOrDefault(candidate =>
                string.Equals(Path.GetFullPath(candidate.SourcePath), fullPath, StringComparison.OrdinalIgnoreCase));
            if (SuperSites(module.Bytecode).Any() &&
                (expected == null || !SuperSites(module.Bytecode).SequenceEqual(SuperSites(expected.Bytecode))))
                supers.Add(module.Name);
            if (InheritsAcrossModules(module.Bytecode) && (expected == null
                    ? InheritanceModules(module, modules).Any(name => pending.Contains(name))
                    : !Constructors(module.Bytecode).SequenceEqual(Constructors(expected.Bytecode))))
                constructors.Add(module.Name);
        }
        return (supers, constructors, string.Join(", ", pending.Order(StringComparer.Ordinal).Select(name => $"'{name}'")));
    }

    // Only functions both images have: methods a pending edit adds or removes are not a difference.
    private static bool SharedNameMarksDiffer(BytecodeModule running, BytecodeModule rebuilt) =>
        running.FunctionIndex.Any(entry => rebuilt.FunctionIndex.TryGetValue(entry.Key, out int index) &&
            running.Functions[entry.Value].IsMarkedSharedNameMethod != rebuilt.Functions[index].IsMarkedSharedNameMethod);

    private static bool FieldsOverMethodsDiffer(BytecodeModule running, BytecodeModule rebuilt) =>
        !ClassMethods.FieldEntries(running).SetEquals(ClassMethods.FieldEntries(rebuilt));

    // The differences that concern what the running image of a module with pending changes holds.
    private static bool PendingClassesDiffer(BytecodeModule running, BytecodeModule rebuilt)
    {
        var before = running.Methods.Classes;
        var after = rebuilt.Methods.Classes;
        bool Added(string name) => before.ContainsKey(name) != after.ContainsKey(name);
        return before.Any(entry => after.TryGetValue(entry.Key, out var kind) && kind != entry.Value) ||
            (running.ClassLineage?.Rows ?? []).Concat(rebuilt.ClassLineage?.Rows ?? []).Any(row => !Added(row.Name) &&
                (running.ClassLineage?.BaseOf(row.Name) ?? "") != (rebuilt.ClassLineage?.BaseOf(row.Name) ?? "")) ||
            !ClassAccessors.Marks(running).SetEquals(ClassAccessors.Marks(rebuilt)) ||
            FieldsOverMethodsDiffer(running, rebuilt) ||
            SharedNameMarksDiffer(running, rebuilt);
    }

    public Task<bool> RollbackAsync()
    {
        RuntimeGeneration? rollback;
        lock (_generationLock)
        {
            _retiredGenerations.RemoveAll(HasFailedInitialization);
            rollback = _retiredGenerations.LastOrDefault();
            if (rollback != null)
                _retiredGenerations.RemoveAt(_retiredGenerations.Count - 1);
        }

        if (rollback == null)
            return Task.FromResult(false);

        PublishGeneration(rollback);
        return Task.FromResult(true);
    }

    private void PublishGeneration(RuntimeGeneration candidate)
    {
        candidate.MarkCurrent();
        candidate.SwappedAt = DateTime.UtcNow;
        var previous = Interlocked.Exchange(ref _activeGeneration, candidate);
        if (previous == null || ReferenceEquals(previous, candidate))
            return;

        previous.MarkRetired();
        if (HasFailedInitialization(previous))
            return; // not a rollback target
        lock (_generationLock)
        {
            _retiredGenerations.Add(previous);
            PruneRetiredGenerations();
        }
    }

    private void PruneRetiredGenerations()
    {
        while (_retiredGenerations.Count > _hotReloadOptions.RetainedGenerations)
        {
            var oldest = _retiredGenerations[0];
            if (oldest.ActiveExecutions != 0)
                break;
            _retiredGenerations.RemoveAt(0);
        }
    }

    private void PruneRetiredGenerationsAfterLease()
    {
        lock (_generationLock)
            PruneRetiredGenerations();
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        if (!TypeScriptCompilation.IsExecutableTypeScriptFile(e.FullPath))
            return;
        _pendingReloads.TryAdd(e.FullPath, 0);
        _reloadDebounceTimer?.Change(_hotReloadOptions.DebounceInterval, Timeout.InfiniteTimeSpan);
    }

    private void OnFileRenamed(object sender, RenamedEventArgs e) => OnFileChanged(sender, e);

    private async Task ProcessPendingReloadsAsync()
    {
        foreach (var filePath in _pendingReloads.Keys)
        {
            if (_pendingReloads.TryRemove(filePath, out _))
                await ReloadAsync(filePath);
        }
    }

    private static async Task<string> ReadSourceSafelyAsync(string filePath, CancellationToken cancellationToken)
    {
        const int attempts = 5;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                return await reader.ReadToEndAsync(cancellationToken);
            }
            catch (IOException) when (attempt < attempts - 1)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(25 * (attempt + 1)), cancellationToken);
            }
        }
    }

    public event EventHandler<ModuleReloadedEventArgs>? ModuleReloaded;
    public event EventHandler<ModuleReloadErrorEventArgs>? ReloadError;

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var watcher in _fileWatchers)
            watcher.Dispose();
        _reloadDebounceTimer?.Dispose();
        _reloadLock.Dispose();

        await ValueTask.CompletedTask;
    }
}
