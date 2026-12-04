using TypeSharp.Semantics.Symbols;
using TypeSharp.Semantics.TypeSystem;
using TypeSharp.Syntax;
using TypeSharp.Syntax.SyntaxTree;

namespace TypeSharp.Semantics.Binder;

public sealed partial class Binder
{
    // RT-97: the types that StrictAssignability compares. They are built only from what is written
    // and only from forms that keep the meaning tsc gives them; for any other form there is none,
    // and the member cannot take part in a field standing for a method.

    private HashSet<string>? _ambiguousTypeNames;

    // Declarations sharing a name are merged or confused with each other, so nothing is said of them.
    private bool IsAmbiguousTypeName(string name)
    {
        if (_ambiguousTypeNames == null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            _ambiguousTypeNames = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<SyntaxNode>();
            if (_source != null)
                pending.Push(_source);
            while (pending.TryPop(out var node))
            {
                IEnumerable<string?> declared = node switch
                {
                    ClassDeclarationSyntax cls => [cls.Name],
                    ClassExpressionSyntax cls => [cls.Name],
                    InterfaceDeclarationSyntax iface => [iface.Name],
                    EnumDeclarationSyntax en => [en.Name],
                    TypeAliasDeclarationSyntax alias => [alias.Name],
                    ImportDeclarationSyntax import => import.NamedImports.Select(n => n.Alias ?? n.Name),
                    _ => []
                };
                foreach (var one in declared)
                    if (one != null && !seen.Add(one))
                        _ambiguousTypeNames.Add(one);
                foreach (var child in node.GetChildren())
                    pending.Push(child);
            }
        }
        return _ambiguousTypeNames.Contains(name);
    }

    private TsType? ExactType(TypeSyntax? syntax)
    {
        switch (syntax)
        {
            case PrimitiveTypeSyntax primitive:
                return TsType.FromToken(primitive.TypeKeyword.Kind);
            case LiteralTypeSyntax literal:
                return literal.LiteralToken.Kind switch
                {
                    TokenKind.NullLiteral => TsType.Null,
                    TokenKind.TrueLiteral => new TsLiteralType(true, TsType.Bool),
                    TokenKind.FalseLiteral => new TsLiteralType(false, TsType.Bool),
                    TokenKind.StringLiteral => new TsLiteralType(literal.LiteralToken.Value?.ToString() ??
                        literal.LiteralToken.Text, TsType.String),
                    _ => null
                };
            case NamedTypeSyntax named:
                return ExactNamedType(named);
            case ArrayTypeSyntax array:
                return ExactType(array.ElementType) is { } element ? new TsArrayType(element, array.IsReadonly) : null;
            case PromiseTypeSyntax promise:
                return ExactType(promise.ElementType) is { } value ? new TsPromiseType(value) : null;
            // The `?` of an optional field or parameter.
            case NullableTypeSyntax nullable:
                return ExactType(nullable.ElementType) is { } present
                    ? new TsUnionType([present, TsType.Undefined])
                    : null;
            case UnionTypeSyntax union:
            {
                var members = union.Types.Select(ExactType).ToList();
                return members.Any(m => m == null) ? null : new TsUnionType(members!);
            }
            case FunctionTypeSyntax function:
                return ExactType(function.ReturnType) is { } result ? ExactSignature(function.Parameters, result) : null;
            default:
                return null;
        }
    }

    private TsType? ExactNamedType(NamedTypeSyntax named)
    {
        var name = named.Name;
        if (LookupTypeParameter(name) != null || _typeValueScopes.Any(scope => scope.ContainsKey(name)) ||
            _typeAliases.ContainsKey(name) || _typeAliasDeclarations.ContainsKey(name))
            return null;
        bool declared = _classTypes.ContainsKey(name) || _interfaceTypes.ContainsKey(name) ||
            _symbolTable.Lookup(name) is LocalSymbol { Type: TsClassType };
        if (named.TypeArguments.Count != 0)
            return !declared && name is "Array" or "Promise" && named.TypeArguments.Count == 1 &&
                ExactType(named.TypeArguments[0]) is { } argument
                    ? name == "Array" ? new TsArrayType(argument) : new TsPromiseType(argument)
                    : null;
        switch (name)
        {
            case "null": return TsType.Null;
            case "undefined": return TsType.Undefined;
            case "unknown": return TsType.Unknown;
            case "never": return TsType.Never;
        }
        if (!declared || IsAmbiguousTypeName(name))
            return null;
        return ResolveNamedType(named) switch
        {
            TsClassType { TypeParameters.Count: 0 } cls => cls,
            TsInterfaceType { TypeParameters.Count: 0 } iface => iface,
            _ => null
        };
    }

    private TsFunctionType? ExactSignature(IReadOnlyList<ParameterSyntax> parameters, TsType returnType)
    {
        var exact = new List<TsParameter>(parameters.Count);
        foreach (var parameter in parameters)
        {
            if (parameter.TypeWasInferred || parameter.IsRest || parameter.Name == "this" ||
                ExactType(parameter.TypeAnnotation) is not { } type)
                return null;
            exact.Add(new TsParameter(parameter.Name, type)
            {
                HasDefault = parameter.DefaultValue != null || parameter.TypeAnnotation is NullableTypeSyntax
            });
        }
        return new TsFunctionType(exact, returnType);
    }

    // A body with no return annotation: its result is `unknown`, which fits only where any result
    // does, unless the body is a literal.
    private TsFunctionType? ExactImplementation(IReadOnlyList<ParameterSyntax> parameters, TypeSyntax? returnType,
        SyntaxNode? body, bool isAsync)
    {
        TsType? result;
        if (returnType != null)
            result = ExactType(returnType);
        else
        {
            // The parser writes an expression body as a `return` that is not inside a block.
            result = ExactLiteralValue((body as ReturnStatementSyntax)?.Value) ?? TsType.Unknown;
            if (isAsync)
                result = new TsPromiseType(result);
        }
        return result == null ? null : ExactSignature(parameters, result);
    }

    private static TsType? ExactLiteralValue(ExpressionSyntax? expression) =>
        (expression as LiteralExpressionSyntax)?.Token.Kind switch
        {
            TokenKind.StringLiteral => TsType.String,
            TokenKind.IntegerLiteral => (expression as LiteralExpressionSyntax)!.Token.Text.EndsWith('n')
                ? TsType.BigInt
                : TsType.Number,
            TokenKind.FloatLiteral => TsType.Number,
            TokenKind.TrueLiteral or TokenKind.FalseLiteral => TsType.Bool,
            _ => null
        };

    // The member of the class that an instance field or a parameter property declares.
    private TsField WithExactType(TsField member, string className, FieldDeclarationSyntax field)
    {
        if (field.IsStatic || field.IsPrivateName || field.HasNonPublicAccess || field.Decorators.Count != 0 ||
            IsAmbiguousTypeName(className))
            return member;
        if (field.HasTypeAnnotation)
            SetAnnotatedType(member, field.TypeAnnotation, field.Initializer);
        else if (field.Initializer is LambdaExpressionSyntax { IsGenerator: false, GenericParameters.Count: 0 } function)
            member.Exact = ExactImplementation(function.Parameters, function.ReturnType, function.Body, function.IsAsync);
        else
            member.Exact = ExactLiteralValue(field.Initializer);
        return member;
    }

    private TsField WithExactType(TsField member, string className, ParameterSyntax parameter)
    {
        if (!parameter.TypeWasInferred && !parameter.HasNonPublicAccess && !IsAmbiguousTypeName(className))
            SetAnnotatedType(member, parameter.TypeAnnotation, parameter.DefaultValue);
        return member;
    }

    // An initial value is checked against the annotation more loosely than StrictAssignability
    // compares, so a field of a function type counts only without one or with a function whose own
    // annotations agree with it.
    private void SetAnnotatedType(TsField member, TypeSyntax annotation, ExpressionSyntax? initializer)
    {
        var exact = ExactType(annotation);
        if (exact is TsFunctionType signature && initializer != null)
        {
            if (initializer is not LambdaExpressionSyntax { IsGenerator: false, GenericParameters.Count: 0 } function ||
                WrittenSignature(function, signature) is not { } written)
                return;
            member.ExactInitialValue = written;
        }
        member.Exact = exact;
    }

    // What the function says of itself, taking from the annotation of the field what it leaves out.
    private TsFunctionType? WrittenSignature(LambdaExpressionSyntax function, TsFunctionType annotated)
    {
        var parameters = new List<TsParameter>(function.Parameters.Count);
        for (int i = 0; i < function.Parameters.Count; i++)
        {
            var parameter = function.Parameters[i];
            var type = !parameter.TypeWasInferred
                ? ExactType(parameter.TypeAnnotation)
                : i < annotated.Parameters.Count ? annotated.Parameters[i].Type : null;
            if (type == null || parameter.IsRest)
                return null;
            parameters.Add(new TsParameter(parameter.Name, type)
            {
                HasDefault = parameter.DefaultValue != null || parameter.TypeAnnotation is NullableTypeSyntax ||
                    parameter.TypeWasInferred && annotated.Parameters[i].HasDefault
            });
        }
        var result = function.ReturnType != null ? ExactType(function.ReturnType) : annotated.ReturnType;
        return result == null ? null : new TsFunctionType(parameters, result);
    }

    private TsFunctionType? ExactClassMethod(string className, IEnumerable<SyntaxNode> classMembers,
        MethodDeclarationSyntax method)
    {
        if (method.IsStatic || method.IsPrivateName || method.HasNonPublicAccess || method.IsOptional ||
            method.GenericParameters.Count != 0 || method.Decorators.Count != 0 || IsAmbiguousTypeName(className) ||
            method.IsAbstract && method.ReturnType == null ||
            classMembers.OfType<MethodDeclarationSyntax>().Count(m => m.Name == method.Name && !m.IsStatic) > 1)
            return null;
        return ExactImplementation(method.Parameters, method.ReturnType, null, method.IsAsync);
    }

    // An interface method needs its whole signature written, and only once.
    private TsFunctionType? ExactInterfaceMethod(InterfaceDeclarationSyntax iface, MethodDeclarationSyntax method) =>
        method.ReturnType == null || method.GenericParameters.Count != 0 || IsAmbiguousTypeName(iface.Name) ||
        iface.Members.OfType<MethodDeclarationSyntax>().Count(m => m.Name == method.Name) > 1 ||
        ExactType(method.ReturnType) is not { } result
            ? null
            : ExactSignature(method.Parameters, result);

    // An index signature or another member the binder does not keep leaves the interface unknown.
    private static bool IsExactInterface(InterfaceDeclarationSyntax iface) =>
        iface.Members.All(m => m is FieldDeclarationSyntax or MethodDeclarationSyntax);

    private TsProperty ExactInterfaceProperty(TsProperty property, InterfaceDeclarationSyntax iface,
        FieldDeclarationSyntax field)
    {
        property.IsOptional = field.TypeAnnotation is NullableTypeSyntax;
        property.Exact = IsAmbiguousTypeName(iface.Name) ? null : ExactType(field.TypeAnnotation);
        return property;
    }

    private TsProperty ExactOptionalMethod(TsProperty property, InterfaceDeclarationSyntax iface,
        MethodDeclarationSyntax method)
    {
        property.IsOptional = true;
        property.Exact = ExactInterfaceMethod(iface, method) is { } signature
            ? new TsUnionType([signature, TsType.Undefined])
            : null;
        return property;
    }
}
