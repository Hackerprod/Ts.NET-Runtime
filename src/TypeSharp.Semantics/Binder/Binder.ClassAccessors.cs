using TypeSharp.Semantics.Symbols;
using TypeSharp.Semantics.TypeSystem;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Diagnostics;
using TypeSharp.Syntax.SyntaxTree;

namespace TypeSharp.Semantics.Binder;

// RT-87: one class declaration of a source unit, for the compilation-wide identity check of
// classes with instance accessors (the runtime finds accessors by the plain class name).
// RT-97 also uses it to find shared names; `Heritage` is the base written in the source (null without
// an `extends` clause) and `Methods` the methods declared with a body.
internal sealed record ClassDeclarationRecord(string Name, TsClassType Type, SourceLocation Location,
    string? Heritage, IReadOnlySet<string> Methods, IReadOnlyList<string> InstanceMethods)
{
    internal bool Extends => Heritage != null;
}

// RT-97: the class declarations of a compilation (or of one unit compiled alone), by name.
internal sealed class ClassNameIndex
{
    private readonly Dictionary<string, (int Count, bool Extends)> _names = new(StringComparer.Ordinal);
    private readonly HashSet<TsClassType> _types = new(ReferenceEqualityComparer.Instance);
    private readonly ILookup<string, ClassDeclarationRecord> _byName;
    // The classes of one module that share a name share their type: the binder merges them.
    private readonly ILookup<TsClassType, ClassDeclarationRecord> _byType;

    internal ClassNameIndex(IEnumerable<ClassDeclarationRecord> declarations)
    {
        declarations = declarations.ToArray();
        _byName = declarations.ToLookup(d => d.Name, StringComparer.Ordinal);
        _byType = declarations.ToLookup(d => d.Type, (IEqualityComparer<TsClassType>)ReferenceEqualityComparer.Instance);
        foreach (var declaration in declarations)
        {
            var seen = _names.GetValueOrDefault(declaration.Name);
            _names[declaration.Name] = (seen.Count + 1, seen.Extends || declaration.Extends);
            _types.Add(declaration.Type);
            _instanceMethods.UnionWith(declaration.InstanceMethods);
        }
    }

    // RT-97: the names a read by name can find a method under.
    internal bool HasInstanceMethods => _instanceMethods.Count != 0;
    internal bool IsInstanceMethod(string name) => _instanceMethods.Contains(name);
    private readonly HashSet<string> _instanceMethods = new(StringComparer.Ordinal);

    internal bool IsDeclared(string name) => _names.ContainsKey(name);
    internal bool Declares(TsClassType type) => _types.Contains(type);
    internal bool IsRepeated(string name) => _names.GetValueOrDefault(name).Count > 1;
    internal bool IsRepeatedWithExtends(string name) => _names.GetValueOrDefault(name) is { Count: > 1, Extends: true };

    // RT-97: why a `super.method(...)` could run a method other than the one the source names, or
    // null.
    internal string? SuperProblem(SuperCallTarget call)
    {
        if (_byType[call.Home].Select(d => d.Heritage).OfType<string>().Distinct(StringComparer.Ordinal).Count() > 1)
            return $"several classes named '{call.Home.Name}' extend different classes";
        var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);
        for (var current = call.Base; current != null && seen.Add(current); current = current.BaseType)
        {
            // Merged declarations answer for each other's base and members.
            if (_byType[current].Count() > 1)
                return $"class '{current.Name}' is declared more than once";
            if (ReferenceEquals(current, call.Declarer))
                break;
        }
        if (call.Declarer.IsBuiltinError)
            return null;
        // The runtime function is "Name::method": another class of that name must not emit it too.
        return _byName[call.Declarer.Name].Count(d => d.Methods.Contains(call.Method)) > 1
            ? $"several classes named '{call.Declarer.Name}' declare '{call.Method}'" : null;
    }

    // RT-97: whether the runtime can look for a method by name from `start`: every class up to the
    // declarer has a name of its own.
    internal bool CanWalk(TsClassType start, TsClassType declarer)
    {
        var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);
        for (var current = start; current != null && seen.Add(current); current = current.BaseType)
        {
            // A builtin Error is reached by its name only while no class of the script takes it.
            if (current.IsBuiltinError)
                return !IsDeclared(current.Name);
            if (IsRepeated(current.Name))
                return false;
            if (ReferenceEquals(current, declarer))
                return true;
        }
        return false;
    }
}

// RT-97: one `super.method(...)` site: the class it is written in, its base class and the nearest
// class from there that declares the method.
internal sealed record SuperCallTarget(TsClassType Home, TsClassType Base, TsClassType Declarer, string Method,
    SourceLocation Location);

public sealed partial class Binder
{
    private readonly Dictionary<(string Name, int Line, int Column), ClassDeclarationRecord> _classDeclarations = new();

    private void RecordClassDeclaration(string name, TsClassType type, SourceRange range, TypeSyntax? heritage,
        IReadOnlyList<SyntaxNode> members) =>
        _classDeclarations.TryAdd((name, range.Start.Line, range.Start.Column), new(name, type, range.Start,
            heritage == null ? null : heritage is NamedTypeSyntax named ? named.Name : heritage.GetType().Name,
            members.OfType<MethodDeclarationSyntax>().Where(m => m.Body != null).Select(m => m.Name)
                .ToHashSet(StringComparer.Ordinal),
            members.OfType<MethodDeclarationSyntax>().Where(m => m.Body != null && !m.IsStatic && !m.IsPrivateName)
                .Select(m => m.Name).ToArray()));

    // Own or inherited public/protected/`private` instance accessor ("#name" ones are static dispatch only).
    internal static bool HasInstanceAccessors(TsClassType type)
    {
        var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);
        for (var current = type; current != null && seen.Add(current); current = current.BaseType)
            if (DeclaresInstanceAccessors(current))
                return true;
        return false;
    }

    // "Class::get:x" is an instance accessor; static ones are spelled "Class::sget:x", so no
    // instance can ever select them by name.
    private static string AccessorFunctionName(string owner, AccessorDeclarationSyntax accessor, bool getter) =>
        $"{owner}::{(accessor.IsStatic ? "s" : "")}{(getter ? "get" : "set")}:{accessor.Name}";

    // Anonymous class expressions are numbered per module. One with instance accessors needs a
    // name that no other module repeats, because the runtime finds accessors by that name.
    private string AnonymousClassName(ClassExpressionSyntax cls, string numbered)
    {
        bool accessors = cls.Members.Any(m => m is AccessorDeclarationSyntax { IsStatic: false, IsPrivateName: false });
        if (!accessors && cls.BaseType is NamedTypeSyntax named)
        {
            var heritage = _symbolTable.Lookup(named.Name) is ClassSymbol symbol
                ? symbol.ClassType
                : _classTypes.GetValueOrDefault(named.Name);
            accessors = heritage != null && HasInstanceAccessors(heritage);
        }
        return accessors && OrdinaryErrorConstruction.Digest(OrdinaryErrorModuleId) is { } digest
            ? numbered + "_" + digest[..16]
            : numbered;
    }

    // True when objects of the class dispatch some instance accessor by name: its own or an
    // inherited one, declared by a class whose name is not in `shared` (names declared by several
    // modules, which stay out of dynamic dispatch).
    internal static bool HasDispatchedAccessors(TsClassType type, IReadOnlySet<string> shared)
    {
        var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);
        for (var current = type; current != null && seen.Add(current); current = current.BaseType)
            if (!shared.Contains(current.Name) && DeclaresInstanceAccessors(current))
                return true;
        return false;
    }

    private static bool DeclaresInstanceAccessors(TsClassType type) =>
        type.Properties.Values.Any(p => (p.HasGetter || p.HasSetter) && !p.IsStatic && !p.IsPrivateName);

    // `S["lit"]` on a class name, where "lit" is a static member the class declares or inherits, is
    // the same expression as `S.lit` (the runtime holds no class object to index). Any other key
    // stays an element access.
    private MemberAccessExpressionSyntax? StaticBracket(ExpressionSyntax expression)
    {
        if (expression is not IndexExpressionSyntax
                { Object: IdentifierExpressionSyntax id, Index: LiteralExpressionSyntax { Token.Value: string key } index } access ||
            index.Token.Kind != TokenKind.StringLiteral || key.StartsWith('#') ||
            _symbolTable.Lookup(id.Name) is not ClassSymbol symbol || !DeclaresStatic(symbol.ClassType, key))
            return null;
        return new MemberAccessExpressionSyntax(id, key, access.IsNullConditional, access.Range)
        {
            ContinuesChain = access.ContinuesChain,
            IsChainRoot = access.IsChainRoot
        };
    }

    private static bool DeclaresStatic(TsClassType type, string name)
    {
        var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);
        for (var current = type; current is { IsSourceClass: true } && seen.Add(current); current = current.BaseType)
            if (current.Fields.TryGetValue(name, out var field) && field.IsStatic ||
                current.Properties.TryGetValue(name, out var property) && property.IsStatic ||
                current.Methods.TryGetValue(name, out var method) && method.IsStatic)
                return true;
        return false;
    }

    private enum ClassMemberKind { Field, Accessor, Method }

    // TS2300 / TS2423 / TS2425 / TS2610 / TS2611: an accessor cannot share its name with a field or
    // method, neither in one class nor along the inheritance chain, and a method cannot redeclare an
    // inherited field. A field initializer would otherwise call the inherited setter, an inherited
    // getter would hide the redeclared method, and the inherited field would hide it too. A field may
    // redeclare an inherited method, as in TypeScript.
    private void ValidateAccessorRedeclarations(TsClassType classType, IReadOnlyList<SyntaxNode> classMembers)
    {
        var members = new List<(string Name, bool IsStatic, ClassMemberKind Kind, SyntaxNode Site)>();
        foreach (var member in classMembers)
            switch (member)
            {
                case FieldDeclarationSyntax f:
                    members.Add((f.Name, f.IsStatic, ClassMemberKind.Field, f));
                    break;
                case AccessorDeclarationSyntax a:
                    members.Add((a.Name, a.IsStatic, ClassMemberKind.Accessor, a));
                    break;
                case MethodDeclarationSyntax m:
                    members.Add((m.Name, m.IsStatic, ClassMemberKind.Method, m));
                    break;
                case ConstructorDeclarationSyntax c:
                    foreach (var p in c.Parameters)
                        if (p.IsPropertyParameter)
                            members.Add((p.Name, false, ClassMemberKind.Field, c));
                    break;
            }

        var accessors = new HashSet<(string, bool)>(members
            .Where(m => m.Kind == ClassMemberKind.Accessor).Select(m => (m.Name, m.IsStatic)));
        var reported = new HashSet<(string, bool)>();
        foreach (var member in members)
            if (member.Kind != ClassMemberKind.Accessor && accessors.Contains((member.Name, member.IsStatic)) &&
                reported.Add((member.Name, member.IsStatic)))
                _diagnostics.Error(
                    $"Class '{classType.Name}' declares '{member.Name}' both as an accessor and as a " +
                    $"{(member.Kind == ClassMemberKind.Field ? "field" : "method")}", member.Site.Range.Start);

        foreach (var member in members)
        {
            if (member.IsStatic || member.Name.StartsWith('#') || reported.Contains((member.Name, false)))
                continue;
            if (InheritedMemberKind(classType, member.Name) is not { } inherited)
                continue;
            bool accessorHere = member.Kind == ClassMemberKind.Accessor;
            bool accessorThere = inherited.Kind == ClassMemberKind.Accessor;
            bool methodOverField = member.Kind == ClassMemberKind.Method && inherited.Kind == ClassMemberKind.Field;
            if (accessorHere == accessorThere && (!methodOverField || ChainRepeatsAName(classType, inherited.Owner)))
                continue;
            // An abstract field may be implemented by an accessor. An abstract accessor or method
            // implemented by another kind is left to ValidateAbstractImplementation.
            if (inherited.IsAbstract)
                continue;
            reported.Add((member.Name, false));
            _diagnostics.Error(
                $"Class '{classType.Name}' cannot redeclare the {Describe(inherited.Kind)} '{member.Name}' " +
                $"inherited from '{inherited.Owner}' as {(accessorHere ? "an accessor" : "a " + Describe(member.Kind))}",
                member.Site.Range.Start, methodOverField ? DiagnosticCode.TS2425 : DiagnosticCode.None);
        }

        static string Describe(ClassMemberKind kind) => kind switch
        {
            ClassMemberKind.Field => "field",
            ClassMemberKind.Accessor => "accessor",
            _ => "method"
        };
    }

    // RT-97: "Ancestor::m" for each instance method an instance field or parameter property of the
    // class redeclares: a typed call of that method must find the field of the object.
    private static IReadOnlyList<string> MethodsRedeclaredAsFields(TsClassType classType,
        IReadOnlyList<SyntaxNode> classMembers)
    {
        var fields = classMembers.OfType<FieldDeclarationSyntax>().Where(f => !f.IsStatic && !f.IsPrivateName)
            .Select(f => f.Name)
            .Concat(classMembers.OfType<ConstructorDeclarationSyntax>().SelectMany(c => c.Parameters)
                .Where(p => p.IsPropertyParameter).Select(p => p.Name));
        var methods = new List<string>();
        foreach (var name in fields)
        {
            var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance) { classType };
            for (var current = classType.BaseType; current != null && !current.IsBuiltinError && seen.Add(current);
                 current = current.BaseType)
                if (current.Methods.TryGetValue(name, out var method) && !method.IsStatic && !method.IsAbstract)
                    methods.Add($"{current.Name}::{method.RuntimeName ?? method.Name}");
        }
        return methods;
    }

    // The binder merges the classes of a module that share a name, also with an imported one, into
    // one type, so along such a chain an inherited field may belong to another class. A class named
    // like an import binding merges into a type called by the exported name, which no chain lookup
    // finds, so the whole module counts as repeating.
    private bool ChainRepeatsAName(TsClassType type, string owner)
    {
        _repeatedClassNames ??= RepeatedClassNames(_source, out _classShadowsImport);
        if (_classShadowsImport)
            return true;
        var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);
        for (var current = type; current != null && seen.Add(current); current = current.BaseType)
        {
            if (_repeatedClassNames.Contains(current.Name))
                return true;
            if (current != type && current.Name == owner)
                break;
        }
        return false;
    }

    private SourceFileSyntax? _source;
    private HashSet<string>? _repeatedClassNames;
    private bool _classShadowsImport;

    private static HashSet<string> RepeatedClassNames(SyntaxNode? source, out bool classShadowsImport)
    {
        var classes = new HashSet<string>(StringComparer.Ordinal);
        var imports = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var repeated = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<SyntaxNode>();
        if (source != null)
            pending.Push(source);
        while (pending.TryPop(out var node))
        {
            IEnumerable<string?> declared = node switch
            {
                ClassDeclarationSyntax cls => [cls.Name],
                ClassExpressionSyntax cls => [cls.Name],
                ImportDeclarationSyntax import => import.NamedImports.Select(n => n.Alias ?? n.Name),
                _ => []
            };
            if (node is ImportDeclarationSyntax { DefaultImport: { } binding })
                imports.Add(binding);
            foreach (var name in declared)
            {
                if (name == null)
                    continue;
                (node is ImportDeclarationSyntax ? imports : classes).Add(name);
                if (!seen.Add(name))
                    repeated.Add(name);
            }
            foreach (var child in node.GetChildren())
                pending.Push(child);
        }
        classShadowsImport = classes.Overlaps(imports);
        return repeated;
    }

    // The nearest script ancestor that declares the instance member. The builtin Error family is not
    // walked: `get message()` over `Error` stays legal.
    private static (ClassMemberKind Kind, bool IsAbstract, string Owner)? InheritedMemberKind(TsClassType type, string name)
    {
        var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance) { type };
        for (var current = type.BaseType; current != null && !current.IsBuiltinError && seen.Add(current);
             current = current.BaseType)
        {
            if (current.Properties.TryGetValue(name, out var property) && !property.IsStatic &&
                (property.HasGetter || property.HasSetter))
                return (ClassMemberKind.Accessor, property.IsAbstract, current.Name);
            if (current.Fields.TryGetValue(name, out var field) && !field.IsStatic)
                return (ClassMemberKind.Field, field.IsAbstract, current.Name);
            if (current.Methods.TryGetValue(name, out var method) && !method.IsStatic)
                return (ClassMemberKind.Method, method.IsAbstract, current.Name);
        }
        return null;
    }
}
