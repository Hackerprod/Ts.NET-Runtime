using TypeSharp.Syntax;

namespace TypeSharp.Semantics.TypeSystem;

internal sealed class TsStringBoxType : TsType
{
    internal static readonly TsStringBoxType Instance = new();
    private TsStringBoxType() { }
    public override string Name => "String";
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;
}

/// <summary>
/// RT-37: `Record&lt;K, V&gt;` for `K` of string, number or a type parameter (literal-union keys expand to an anonymous
/// interface instead). Values are ordinary property bags at runtime; the type is semantic only. Reads give `V`.
/// RT-42: the exact `Record&lt;string, number&gt;` (formerly a separate read-only GC-13 type) is the same type.
/// </summary>
public sealed class TsRecordType : TsType
{
    public TsType KeyType { get; }
    public TsType ValueType { get; }
    public override string Name => $"Record<{KeyType.Name}, {ValueType.Name}>";
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;

    public TsRecordType(TsType keyType, TsType valueType)
    {
        KeyType = keyType;
        ValueType = valueType;
    }

    internal bool AcceptsStringKeys => KeyType is TsAnyType or TsTypeParameter ||
        KeyType is TsPrimitiveType { Name: "string" };

    /// <summary>Whether a source of this shape can fill a record: every member value must be compatible with V.</summary>
    internal bool AcceptsSource(TsType source)
    {
        switch (source)
        {
            case TsRecordType other:
                return (other.KeyType.Equals(KeyType) || other.KeyType is TsAnyType || KeyType is TsAnyType ||
                        other.KeyType is TsTypeParameter || KeyType is TsTypeParameter ||
                        KeyType is TsPrimitiveType { Name: "string" } || IsCompatibleWith(other.KeyType, KeyType)) &&
                       IsCompatibleWith(other.ValueType, ValueType);
            case TsClassType { Name: "Object" } literal when literal.IndexSignatures.Count == 0:
                return literal.Fields.Values.All(f => IsCompatibleWith(f.Type, ValueType));
            case TsClassType or TsInterfaceType or TsMapType:
                return ValueType is TsAnyType;
            default:
                return false;
        }
    }
}


public abstract class TsType : IEquatable<TsType>
{
    public abstract string Name { get; }
    public abstract bool IsValueType { get; }
    public abstract bool IsReferenceType { get; }

    public virtual bool Equals(TsType? other) => GetType() == other?.GetType() && Name == other.Name;
    public override bool Equals(object? obj) => Equals(obj as TsType);
    public override int GetHashCode() => HashCode.Combine(GetType(), Name);
    public override string ToString() => Name;

    public virtual bool IsAssignableTo(TsType other) => Equals(other);

    public static bool IsCompatibleWith(TsType source, TsType target)
    {
        if (source is TsAnyType || target is TsAnyType)
            return true;
        if (source is TsNeverType)
            return true;
        if (target is TsUnknownType)
            return true;
        if (source is TsUnknownType)
            return target is TsUnknownType;
        if (target is TsNeverType)
            return source is TsNeverType;
        if (target is TsIntersectionType targetIntersection)
            return targetIntersection.Types.All(t => IsCompatibleWith(source, t));
        if (source is TsIntersectionType sourceIntersection)
            return sourceIntersection.Types.Any(t => IsCompatibleWith(t, target));
        if (source is TsUnionType sourceUnionForTarget && target is TsUnionType targetUnionForSource)
            return sourceUnionForTarget.Types.All(sourceMember =>
                targetUnionForSource.Types.Any(targetMember => IsCompatibleWith(sourceMember, targetMember)));
        if (target is TsUnionType targetUnion)
            return targetUnion.Types.Any(t => IsCompatibleWith(source, t));
        if (source is TsUnionType sourceUnion)
            return sourceUnion.Types.All(t => IsCompatibleWith(t, target));
        // Erased generics: an unconstrained type parameter accepts and
        // provides any value at the boundary.
        if (source is TsTypeParameter || target is TsTypeParameter)
            return true;
        if (source is TsNullType)
            return target is TsNullType || target is TsNullableType || target is TsUnionType;
        if (source is TsUndefinedType)
            return target is TsUndefinedType || target.Equals(Void) || target is TsNullableType || target is TsUnionType;

        if (source.Equals(target)) return true;

        // RT-37: Record<K, V> targets accept records, object literals and (for any values) other objects member-wise.
        if (target is TsRecordType recordTarget)
            return recordTarget.AcceptsSource(source);
        if (source is TsRecordType && target is TsClassType { Name: "Object" } plainObject &&
            plainObject.Fields.Count == 0 && plainObject.Properties.Count == 0)
            return true;

        if (source is not TsNullableType &&
            target is TsNullableType { ElementType: TsUnionType nullableUnion } &&
            IsCompatibleWithNullableUnionMember(source, nullableUnion))
            return true;

        if (source is TsLiteralType sourceLiteral && target is not TsLiteralType)
            return IsCompatibleWith(sourceLiteral.BaseType, target);

        if (IsImplicitNumericWidening(source, target)) return true;

        if (SatisfiesStructuralContract(source, target)) return true;

        if (source.IsAssignableTo(target)) return true;
        if (target.IsAssignableTo(source)) return true;

        if (source is TsNullableType nullable && nullable.ElementType.IsAssignableTo(target))
            return false;

        if (target is TsNullableType targetNullable &&
            (source.IsAssignableTo(targetNullable.ElementType) ||
             IsImplicitNumericWidening(source, targetNullable.ElementType)))
            return true;

        return false;
    }

    private static bool IsCompatibleWithNullableUnionMember(TsType source, TsType member) => member switch
    {
        TsUnionType union => union.Types.Any(type => IsCompatibleWithNullableUnionMember(source, type)),
        TsIntersectionType intersection => intersection.Types.All(type => IsCompatibleWithNullableUnionMember(source, type)),
        TsLiteralType literal => source.Equals(literal),
        _ => IsCompatibleWith(source, member)
    };

    private static bool SatisfiesStructuralContract(TsType source, TsType target)
    {
        source = UnwrapGenericDefinition(source);
        target = UnwrapGenericDefinition(target);

        return target switch
        {
            TsInterfaceType targetInterface => SatisfiesInterface(source, targetInterface),
            TsFunctionType targetFunction when source is TsFunctionType sourceFunction =>
                IsFunctionAssignable(sourceFunction, targetFunction),
            _ => false
        };
    }

    private static TsType UnwrapGenericDefinition(TsType type) =>
        type is TsGenericType generic ? generic.Definition : type;

    /// <summary>
    /// ECMAScript/TypeScript <c>Awaited&lt;T&gt;</c>: unwraps Promise recursively and maps over union and
    /// nullable members. any/unknown, type parameters and non-promise types are returned unchanged
    /// (same instance). Thenable objects are not unwrapped.
    /// </summary>
    public static TsType AwaitedType(TsType type)
    {
        switch (type)
        {
            case TsPromiseType promise:
                return AwaitedType(promise.ElementType);
            case TsNullableType nullable:
            {
                var inner = AwaitedType(nullable.ElementType);
                return ReferenceEquals(inner, nullable.ElementType) ? type : new TsNullableType(inner);
            }
            case TsUnionType union:
            {
                var changed = false;
                var members = new List<TsType>(union.Types.Count);
                foreach (var member in union.Types)
                {
                    var mapped = AwaitedType(member);
                    changed |= !ReferenceEquals(mapped, member);
                    if (mapped is TsUnionType nested)
                    {
                        foreach (var n in nested.Types)
                            if (!members.Contains(n)) members.Add(n);
                    }
                    else if (!members.Contains(mapped))
                        members.Add(mapped);
                }
                if (!changed) return type;
                return members.Count == 1 ? members[0] : new TsUnionType(members);
            }
            default:
                return type;
        }
    }

    /// <summary>True when the type is, or contains as a union/nullable member, a Promise.</summary>
    public static bool ContainsPromise(TsType type) => type switch
    {
        TsPromiseType => true,
        TsNullableType nullable => ContainsPromise(nullable.ElementType),
        TsUnionType union => union.Types.Any(ContainsPromise),
        _ => false
    };

    public static IReadOnlyDictionary<string, TsType> CreateGenericMap(
        IReadOnlyList<TsTypeParameter> parameters,
        IReadOnlyList<TsType> arguments)
    {
        var map = new Dictionary<string, TsType>(StringComparer.Ordinal);
        for (int i = 0; i < parameters.Count && i < arguments.Count; i++)
            map[parameters[i].Name] = arguments[i];
        return map;
    }

    public static TsType Substitute(TsType type, IReadOnlyDictionary<string, TsType> genericArguments)
    {
        if (genericArguments.Count == 0)
            return type;

        return type switch
        {
            TsTypeParameter parameter when genericArguments.TryGetValue(parameter.Name, out var replacement) => replacement,
            TsArrayType array => new TsArrayType(Substitute(array.ElementType, genericArguments), array.IsReadonly),
            TsTupleType tuple => new TsTupleType(tuple.ElementTypes.Select(t => Substitute(t, genericArguments)).ToList()),
            TsMapType map => new TsMapType(
                Substitute(map.KeyType, genericArguments),
                Substitute(map.ValueType, genericArguments)),
            TsRecordType record => new TsRecordType(
                Substitute(record.KeyType, genericArguments),
                Substitute(record.ValueType, genericArguments)),
            TsNullableType nullable => new TsNullableType(Substitute(nullable.ElementType, genericArguments)),
            TsPromiseType promise => new TsPromiseType(AwaitedType(Substitute(promise.ElementType, genericArguments))),
            TsUnionType union => new TsUnionType(union.Types.Select(t => Substitute(t, genericArguments)).ToList()),
            TsIntersectionType intersection => new TsIntersectionType(intersection.Types.Select(t => Substitute(t, genericArguments)).ToList()),
            TsFunctionType function => new TsFunctionType(
                function.Parameters.Select(p => new TsParameter(p.Name, Substitute(p.Type, genericArguments))
                {
                    HasDefault = p.HasDefault,
                    DefaultValue = p.DefaultValue,
                    IsRest = p.IsRest
                }).ToList(),
                Substitute(function.ReturnType, genericArguments))
            {
                HasDynamicSignature = function.HasDynamicSignature
            },
            TsGenericType generic => new TsGenericType(
                Substitute(generic.Definition, genericArguments),
                generic.TypeArguments.Select(t => Substitute(t, genericArguments)).ToList()),
            _ => type
        };
    }

    private static bool SatisfiesInterface(TsType source, TsInterfaceType target) =>
        StructuralCheck.Run(source, target, StructuralQuestion.Compatible, SatisfiesMembers);

    private static bool SatisfiesMembers(TsType source, TsInterfaceType target)
    {
        // RT-38: every base is checked against its members as seen from `target` (generic base arguments applied).
        foreach (var (declaring, map) in target.Bases())
        {
            foreach (var declared in declaring.Properties.Values)
            {
                var required = declared.WithMap(map);
                if (!TryGetReadableMemberType(source, required.Name, out var actualType))
                {
                    if (required.Type is TsNullableType)
                        continue;
                    return false;
                }
                if (!IsCompatibleWith(actualType, required.Type))
                    return false;
            }

            foreach (var declared in declaring.Methods.Values)
            {
                var required = declared.WithMap(map);
                var requiredFunction = new TsFunctionType(required.Parameters, required.ReturnType);
                if (!TryGetMethod(source, required.Name, out var actualMethod))
                {
                    // RT-97: a field stands for the method. Then every member of the interface is
                    // checked strictly, so that nothing fits here that tsc refuses.
                    if (!HasInstanceField(source, required.Name) || !StrictAssignability.Satisfies(source, target))
                        return false;
                    StrictAssignability.FieldMatches++;
                    if (!StrictAssignability.Satisfies(source, target, subtype: true))
                        StrictAssignability.FieldMatchesBelowSubtype++;
                    return true;
                }

                var actualFunction = new TsFunctionType(actualMethod.Parameters, actualMethod.ReturnType);
                if (!IsFunctionAssignable(actualFunction, requiredFunction))
                    return false;
            }
        }

        return true;
    }

    private static bool TryGetReadableMemberType(TsType source, string name, out TsType type)
    {
        source = UnwrapGenericDefinition(source);

        switch (source)
        {
            case TsClassType cls:
                for (var current = cls; current != null; current = current.BaseType)
                {
                    if (current.Fields.TryGetValue(name, out var field))
                    {
                        type = field.Type;
                        return true;
                    }
                    if (current.Properties.TryGetValue(name, out var property))
                    {
                        type = property.Type;
                        return true;
                    }
                }
                break;
            case TsInterfaceType iface:
                if (iface.TryFindProperty(name, out var ifaceProperty))
                {
                    type = ifaceProperty.Type;
                    return true;
                }
                break;
        }

        type = Void;
        return false;
    }

    private static bool HasInstanceField(TsType source, string name)
    {
        for (var current = UnwrapGenericDefinition(source) as TsClassType; current != null; current = current.BaseType)
            if (current.Fields.TryGetValue(name, out var field))
                return !field.IsStatic;
        return false;
    }

    private static bool TryGetMethod(TsType source, string name, out TsMethod method)
    {
        source = UnwrapGenericDefinition(source);

        switch (source)
        {
            case TsClassType cls:
                for (var current = cls; current != null; current = current.BaseType)
                {
                    if (current.Methods.TryGetValue(name, out method!))
                        return true;
                }
                break;
            case TsInterfaceType iface:
                if (iface.TryFindMethod(name, out method!))
                    return true;
                break;
        }

        method = null!;
        return false;
    }

    internal static bool IsFunctionAssignable(TsFunctionType source, TsFunctionType target)
    {
        var pairedCount = Math.Min(source.Parameters.Count, target.Parameters.Count);
        for (int i = 0; i < pairedCount; i++)
        {
            // A callback that accepts a wider parameter type can stand in for
            // one that will be called with a narrower type.
            if (!AreParameterTypesCompatible(target.Parameters[i], source.Parameters[i]))
                return false;
        }

        for (int i = pairedCount; i < source.Parameters.Count; i++)
        {
            if (!source.Parameters[i].HasDefault || source.Parameters[i].IsRest)
                return false;
        }

        // The caller is free to ignore a return value when expecting void.
        return target.ReturnType.Equals(Void) || IsCompatibleWith(source.ReturnType, target.ReturnType);
    }

    internal static bool AreParameterTypesCompatible(TsParameter target, TsParameter source)
    {
        if (IsCompatibleWith(target.Type, source.Type))
            return true;

        if ((target.HasDefault || target.Type is TsNullableType) && source.HasDefault)
        {
            var targetType = target.Type is TsNullableType nullableTarget
                ? nullableTarget.ElementType
                : target.Type;
            var sourceType = source.Type is TsNullableType nullableSource
                ? nullableSource.ElementType
                : source.Type;
            return IsCompatibleWith(targetType, sourceType);
        }

        return false;
    }

    // Lossless implicit widenings only: narrower ints into wider ints of the
    // same signedness family, and any int into the floating types. Narrowing
    // and float→int always stay explicit. int64 → float64/number is allowed (RT-16):
    // int64 is a number-class carrier (GC-04); uint64 is bigint-class and never widens.
    private static bool IsImplicitNumericWidening(TsType source, TsType target)
    {
        if (source is not TsPrimitiveType s || target is not TsPrimitiveType t)
            return false;
        if (!s.IsNumericType || !t.IsNumericType)
            return false;

        // number ≡ float64 for interop with TypeScript-style annotations.
        string src = s.Name == "number" ? "float64" : s.Name;
        string dst = t.Name == "number" ? "float64" : t.Name;
        if (src == dst) return true;

        return dst switch
        {
            "int16" => src is "int8" or "uint8",
            "int32" => src is "int8" or "uint8" or "int16" or "uint16",
            "int64" => src is "int8" or "uint8" or "int16" or "uint16" or "int32" or "uint32",
            "uint16" => src is "uint8",
            "uint32" => src is "uint8" or "uint16",
            "uint64" => src is "uint8" or "uint16" or "uint32",
            "float32" => src is "int8" or "uint8" or "int16" or "uint16",
            "float64" => src is "int8" or "uint8" or "int16" or "uint16" or "int32" or "uint32" or "int64" or "float32",
            "decimal" => src is "int8" or "uint8" or "int16" or "uint16" or "int32" or "uint32" or "int64" or "uint64",
            _ => false
        };
    }

    // Primitive type singletons
    public static readonly TsPrimitiveType Void = new("void", true);
    public static readonly TsNullType Null = new();
    public static readonly TsUndefinedType Undefined = new();
    public static readonly TsPrimitiveType Bool = new("bool", true);
    public static readonly TsPrimitiveType Int8 = new("int8", true);
    public static readonly TsPrimitiveType UInt8 = new("uint8", true);
    public static readonly TsPrimitiveType Int16 = new("int16", true);
    public static readonly TsPrimitiveType UInt16 = new("uint16", true);
    public static readonly TsPrimitiveType Int32 = new("int32", true);
    public static readonly TsPrimitiveType UInt32 = new("uint32", true);
    public static readonly TsPrimitiveType Int64 = new("int64", true);
    public static readonly TsPrimitiveType UInt64 = new("uint64", true);
    public static readonly TsPrimitiveType Float32 = new("float32", true);
    public static readonly TsPrimitiveType Float64 = new("float64", true);
    public static readonly TsPrimitiveType Decimal = new("decimal", true);
    public static readonly TsPrimitiveType BigInt = new("bigint", true);
    public static readonly TsPrimitiveType String = new("string", false);
    public static readonly TsPrimitiveType Bytes = new("bytes", false);
    public static readonly TsPrimitiveType DateTime = new("datetime", false);
    public static readonly TsPrimitiveType Guid = new("guid", false);
    public static readonly TsPrimitiveType Number = new("number", true); // alias for float64
    public static readonly TsAnyType Any = new();
    public static readonly TsUnknownType Unknown = new();
    public static readonly TsNeverType Never = new();
    public static readonly TsSymbolType Symbol = new();

    public static TsType FromToken(TokenKind kind) => kind switch
    {
        TokenKind.VoidKeyword => Void,
        TokenKind.BoolKeyword => Bool,
        TokenKind.Int8Keyword => Int8,
        TokenKind.UInt8Keyword => UInt8,
        TokenKind.Int16Keyword => Int16,
        TokenKind.UInt16Keyword => UInt16,
        TokenKind.Int32Keyword => Int32,
        TokenKind.UInt32Keyword => UInt32,
        TokenKind.Int64Keyword => Int64,
        TokenKind.UInt64Keyword => UInt64,
        TokenKind.Float32Keyword => Float32,
        TokenKind.Float64Keyword => Float64,
        TokenKind.DecimalKeyword => Decimal,
        TokenKind.BigintKeyword => BigInt,
        TokenKind.StringKeyword => String,
        TokenKind.BytesKeyword => Bytes,
        TokenKind.DateTimeKeyword => DateTime,
        TokenKind.GuidKeyword => Guid,
        TokenKind.NumberKeyword => Number,
        TokenKind.AnyKeyword => Any,
        _ => throw new ArgumentException($"Token kind {kind} is not a primitive type")
    };

    public bool IsNumeric => this is TsPrimitiveType p && p.IsNumericType ||
                             this is TsLiteralType literal && literal.BaseType.IsNumeric;
}

public sealed class TsAnyType : TsType
{
    public override string Name => "any";
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;
    public override bool IsAssignableTo(TsType other) => true;
}

public sealed class TsUnknownType : TsType
{
    public override string Name => "unknown";
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;
}

public sealed class TsNeverType : TsType
{
    public override string Name => "never";
    public override bool IsValueType => true;
    public override bool IsReferenceType => false;
    public override bool IsAssignableTo(TsType other) => true;
}

public sealed class TsSymbolType : TsType
{
    public override string Name => "symbol";
    public override bool IsValueType => true;
    public override bool IsReferenceType => false;
}

public sealed class TsLiteralType : TsType
{
    public object? Value { get; }
    public TsType BaseType { get; }
    public override string Name => Value switch
    {
        string { Length: 0 } => "\"\"",
        string text => $"'{text}'",
        bool flag => flag ? "true" : "false",
        null => "null",
        double number => TypeSharp.Syntax.NumberFormatting.ToJsString(number),
        IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => Value?.ToString() ?? "undefined"
    };
    public override bool IsValueType => BaseType.IsValueType;
    public override bool IsReferenceType => BaseType.IsReferenceType;

    public TsLiteralType(object? value, TsType baseType)
    {
        Value = value;
        BaseType = baseType;
    }

    public override bool Equals(TsType? other)
    {
        return other is TsLiteralType literal &&
               Equals(Value, literal.Value) &&
               BaseType.Equals(literal.BaseType);
    }

    public override int GetHashCode() => HashCode.Combine(Value, BaseType);
    public override bool IsAssignableTo(TsType other) =>
        Equals(other) || BaseType.Equals(other) || BaseType.IsAssignableTo(other);
}

public sealed class TsPrimitiveType : TsType
{
    public override string Name { get; }
    public override bool IsValueType { get; }
    public override bool IsReferenceType => !IsValueType;
    public bool IsNumericType { get; }

    internal TsPrimitiveType(string name, bool isValueType)
    {
        Name = name;
        IsValueType = isValueType;
        IsNumericType = name is "int8" or "uint8" or "int16" or "uint16" or
            "int32" or "uint32" or "int64" or "uint64" or
            "float32" or "float64" or "decimal" or "bigint" or "number";
    }
}

public sealed class TsNullType : TsType
{
    public override string Name => "null";
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;

    public override bool IsAssignableTo(TsType other)
    {
        if (other is TsNullableType) return true;
        if (other is TsUnionType u) return u.Types.Any(t => t is TsNullableType);
        return false;
    }
}

public sealed class TsClassType : TsType
{
    public override string Name { get; }
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;
    public TsClassType? BaseType { get; set; }
    public List<TsType> ImplementedInterfaces { get; } = new();
    public Dictionary<string, TsField> Fields { get; } = new();
    public Dictionary<string, TsProperty> Properties { get; } = new();
    public Dictionary<string, TsMethod> Methods { get; } = new();
    public List<TsIndexSignature> IndexSignatures { get; } = new();
    public TsMethod? Constructor { get; set; }
    public List<TsTypeParameter> TypeParameters { get; } = new();
    public int GenerationId { get; set; }
    public bool IsAbstract { get; set; }
    /// <summary>RT-12: one of the compiler-provided Error family classes (Error, TypeError, ...), not a source declaration.</summary>
    public bool IsBuiltinError { get; init; }
    /// <summary>RT-87: declared by a script class declaration, not a compiler-provided namespace.</summary>
    internal bool IsSourceClass { get; set; }

    public TsClassType(string name)
    {
        Name = name;
    }

    public override bool IsAssignableTo(TsType other)
    {
        if (Equals(other)) return true;
        if (BaseType != null) return BaseType.IsAssignableTo(other);
        return ImplementedInterfaces.Any(i => i.IsAssignableTo(other));
    }
}

public sealed class TsInterfaceType : TsType
{
    public override string Name { get; }
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;
    public Dictionary<string, TsProperty> Properties { get; } = new();
    public Dictionary<string, TsMethod> Methods { get; } = new();
    public List<TsType> ExtendedInterfaces { get; } = new();
    public List<TsTypeParameter> TypeParameters { get; } = new();
    public bool IsStructural { get; set; } = true;
    // RT-97: declared by a script interface whose members StrictAssignability all sees.
    internal bool IsExact { get; set; }

    public TsInterfaceType(string name)
    {
        Name = name;
    }

    /// <summary>Own property, else the first one found walking the extended interfaces (type arguments of generic bases applied).</summary>
    public bool TryFindProperty(string name, out TsProperty property)
    {
        foreach (var (iface, map) in Bases())
        {
            if (iface.Properties.TryGetValue(name, out var found))
            {
                property = found.WithMap(map);
                return true;
            }
        }
        property = null!;
        return false;
    }

    /// <summary>Own method, else the first one found walking the extended interfaces (type arguments of generic bases applied).</summary>
    public bool TryFindMethod(string name, out TsMethod method)
    {
        foreach (var (iface, map) in Bases())
        {
            if (iface.Methods.TryGetValue(name, out var found))
            {
                method = found.WithMap(map);
                return true;
            }
        }
        method = null!;
        return false;
    }

    /// <summary>Own plus inherited properties; a member declared nearer wins. Types are seen from this interface.</summary>
    public IEnumerable<TsProperty> AllProperties()
    {
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (iface, map) in Bases())
            foreach (var property in iface.Properties.Values)
                if (seenNames.Add(property.Name)) yield return property.WithMap(map);
    }

    /// <summary>Own plus inherited methods; a member declared nearer wins. Types are seen from this interface.</summary>
    public IEnumerable<TsMethod> AllMethods()
    {
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (iface, map) in Bases())
            foreach (var method in iface.Methods.Values)
                if (seenNames.Add(method.Name)) yield return method.WithMap(map);
    }

    private static readonly IReadOnlyDictionary<string, TsType> NoMap = new Dictionary<string, TsType>();

    /// <summary>
    /// RT-38: this interface and every base (depth first, each definition once, nearest wins), each with the map
    /// from that base's own type parameters to types expressed in this interface's terms. Arguments are composed
    /// through the chain (`E extends D&lt;string&gt;`, `D&lt;U&gt; extends B&lt;U[]&gt;` gives B.T := string[]); a missing argument takes the
    /// parameter default, otherwise the parameter stays (erased) as before. Bases are TsInterfaceType or TsGenericType.
    /// </summary>
    public List<(TsInterfaceType Iface, IReadOnlyDictionary<string, TsType> Map)> Bases()
    {
        var seen = new HashSet<TsInterfaceType>(ReferenceEqualityComparer.Instance);
        var order = new List<(TsInterfaceType, IReadOnlyDictionary<string, TsType>)>();
        void Visit(TsInterfaceType iface, IReadOnlyDictionary<string, TsType> map)
        {
            if (!seen.Add(iface)) return;
            order.Add((iface, map));
            foreach (var entry in iface.ExtendedInterfaces)
                if (TryUnwrapBase(entry, out var definition, out var arguments))
                    Visit(definition, BaseMap(definition, arguments, map));
        }
        Visit(this, NoMap);
        return order;
    }

    internal static bool TryUnwrapBase(TsType entry, out TsInterfaceType definition, out IReadOnlyList<TsType> arguments)
    {
        switch (entry)
        {
            case TsInterfaceType plain:
                definition = plain;
                arguments = Array.Empty<TsType>();
                return true;
            case TsGenericType { Definition: TsInterfaceType generic } reference:
                definition = generic;
                arguments = reference.TypeArguments;
                return true;
        }
        definition = null!;
        arguments = Array.Empty<TsType>();
        return false;
    }

    internal static IReadOnlyDictionary<string, TsType> BaseMap(
        TsInterfaceType definition, IReadOnlyList<TsType> arguments, IReadOnlyDictionary<string, TsType> outer)
    {
        if (definition.TypeParameters.Count == 0) return NoMap;
        var map = new Dictionary<string, TsType>(StringComparer.Ordinal);
        for (int i = 0; i < definition.TypeParameters.Count; i++)
        {
            var parameter = definition.TypeParameters[i];
            if (i < arguments.Count)
                map[parameter.Name] = Substitute(arguments[i], outer);
            else if (parameter.DefaultType != null)
                map[parameter.Name] = Substitute(parameter.DefaultType, map);
        }
        return map;
    }

    public override bool IsAssignableTo(TsType other)
    {
        if (Equals(other)) return true;
        return other is TsInterfaceType iface &&
            StructuralCheck.Run(this, iface, StructuralQuestion.Declared, HasMembersOf);
    }

    private static bool HasMembersOf(TsType source, TsInterfaceType target)
    {
        var own = (TsInterfaceType)source;
        return target.AllProperties().All(p =>
                own.TryFindProperty(p.Name, out var found) &&
                IsCompatibleWith(found.Type, p.Type)) &&
            target.AllMethods().All(m =>
                own.TryFindMethod(m.Name, out var method) &&
                new TsFunctionType(method.Parameters, method.ReturnType).IsAssignableTo(
                    new TsFunctionType(m.Parameters, m.ReturnType)));
    }
}

public sealed class TsEnumType : TsType
{
    public override string Name { get; }
    public override bool IsValueType => true;
    public override bool IsReferenceType => false;
    public Dictionary<string, TsEnumMember> Members { get; } = new();

    public TsEnumType(string name)
    {
        Name = name;
    }
}

public sealed class TsArrayType : TsType
{
    public TsType ElementType { get; }
    public bool IsReadonly { get; }
    public override string Name => IsReadonly ? $"readonly {ElementType}[]" : $"{ElementType}[]";
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;

    public TsArrayType(TsType elementType, bool isReadonly = false)
    {
        ElementType = elementType;
        IsReadonly = isReadonly;
    }

    public override bool IsAssignableTo(TsType other)
    {
        if (other is TsArrayType arr)
            return (!IsReadonly || arr.IsReadonly) &&
                   (ElementType.IsAssignableTo(arr.ElementType) ||
                    arr.ElementType is TsAnyType || ElementType is TsAnyType);
        if (other is TsTupleType tuple)
        {
            if (IsReadonly)
                return false;
            return tuple.ElementTypes.All(t => ElementType.IsAssignableTo(t) || t is TsAnyType);
        }
        return base.IsAssignableTo(other);
    }
}

// Fixed-shape tuple `[A, B, …]`. Indexing with a constant yields the exact
// element type; dynamic indexing yields the union of element types.
public sealed class TsTupleType : TsType
{
    public List<TsType> ElementTypes { get; }
    public override string Name => $"[{string.Join(", ", ElementTypes.Select(t => t.Name))}]";
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;

    public TsTupleType(List<TsType> elementTypes)
    {
        ElementTypes = elementTypes;
    }

    public TsType UnifiedElementType()
    {
        if (ElementTypes.Count == 0) return Any;
        var first = ElementTypes[0];
        return ElementTypes.All(t => t.Equals(first)) ? first : Any;
    }

    public override bool IsAssignableTo(TsType other)
    {
        if (other is TsTupleType tuple)
        {
            return ElementTypes.Count == tuple.ElementTypes.Count &&
                   ElementTypes.Zip(tuple.ElementTypes).All(pair => pair.First.IsAssignableTo(pair.Second));
        }
        if (other is TsArrayType arr)
            return ElementTypes.All(t => t.IsAssignableTo(arr.ElementType)) || arr.ElementType is TsAnyType;
        return base.IsAssignableTo(other);
    }
}

public sealed class TsMapType : TsType
{
    public TsType KeyType { get; }
    public TsType ValueType { get; }
    public override string Name => $"Map<{KeyType}, {ValueType}>";
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;

    public TsMapType(TsType keyType, TsType valueType)
    {
        KeyType = keyType;
        ValueType = valueType;
    }
}

public sealed class TsSetType : TsType
{
    public TsType ElementType { get; }
    public override string Name => $"Set<{ElementType}>";
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;

    public TsSetType(TsType elementType)
    {
        ElementType = elementType;
    }
}

public sealed class TsNullableType : TsType
{
    public TsType ElementType { get; }
    public override string Name => $"{ElementType}?";
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;

    public TsNullableType(TsType elementType)
    {
        ElementType = elementType;
    }

    public override bool IsAssignableTo(TsType other)
    {
        if (other is TsNullableType nullable) return ElementType.IsAssignableTo(nullable.ElementType);
        return false;
    }
}

public sealed class TsPromiseType : TsType
{
    public TsType ElementType { get; }
    public override string Name => $"Promise<{ElementType}>";
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;

    public TsPromiseType(TsType elementType)
    {
        ElementType = elementType;
    }
}

public sealed class TsFunctionType : TsType
{
    public List<TsParameter> Parameters { get; }
    public TsType ReturnType { get; }
    public bool HasDynamicSignature { get; set; }
    public override string Name => $"({string.Join(", ", Parameters.Select(p => p.Type.Name))}) => {ReturnType.Name}";
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;

    public TsFunctionType(List<TsParameter> parameters, TsType returnType)
    {
        Parameters = parameters;
        ReturnType = returnType;
    }

    public override bool IsAssignableTo(TsType other)
    {
        if (Equals(other)) return true;
        if (other is not TsFunctionType target)
            return false;
        return TsType.IsFunctionAssignable(this, target);
    }
}

public sealed class TsUnionType : TsType
{
    public List<TsType> Types { get; }
    public override string Name => string.Join(" | ", Types.Select(t => t.Name));
    public override bool IsValueType => Types.All(t => t.IsValueType);
    public override bool IsReferenceType => Types.Any(t => t.IsReferenceType);

    public TsUnionType(List<TsType> types)
    {
        Types = types;
    }

    public override bool IsAssignableTo(TsType other)
    {
        return Types.All(t => t.IsAssignableTo(other));
    }
}

public sealed class TsUndefinedType : TsType
{
    public override string Name => "undefined";
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;

    public override bool IsAssignableTo(TsType other)
    {
        return other is TsUndefinedType ||
               other.Equals(TsType.Void) ||
               other is TsNullableType ||
               other is TsUnionType;
    }
}

public sealed class TsIntersectionType : TsType
{
    public List<TsType> Types { get; }
    public override string Name => string.Join(" & ", Types.Select(t => t.Name));
    public override bool IsValueType => Types.All(t => t.IsValueType);
    public override bool IsReferenceType => Types.Any(t => t.IsReferenceType);

    public TsIntersectionType(List<TsType> types)
    {
        Types = types;
    }

    public override bool IsAssignableTo(TsType other)
    {
        return Types.Any(t => t.IsAssignableTo(other));
    }
}

public sealed class TsTypeParameter : TsType
{
    public string ParameterName { get; }
    public override string Name => ParameterName;
    public override bool IsValueType => false;
    public override bool IsReferenceType => true;
    public bool IsConst { get; set; }
    public TsType? Constraint { get; set; }
    public TsType? DefaultType { get; set; }

    public TsTypeParameter(string parameterName, bool isConst = false)
    {
        ParameterName = parameterName;
        IsConst = isConst;
    }
}

public sealed class TsGenericType : TsType
{
    public TsType Definition { get; }
    public List<TsType> TypeArguments { get; }
    public override string Name => $"{Definition.Name}<{string.Join(", ", TypeArguments.Select(t => t.Name))}>";
    public override bool IsValueType => Definition.IsValueType;
    public override bool IsReferenceType => Definition.IsReferenceType;

    public TsGenericType(TsType definition, List<TsType> typeArguments)
    {
        Definition = definition;
        TypeArguments = typeArguments;
    }
}

// Members
public sealed class TsField
{
    public string Name { get; }
    public TsType Type { get; }
    public bool IsReadonly { get; set; }
    public bool IsStatic { get; set; }
    public bool IsAbstract { get; set; }
    public bool IsPrivateName { get; set; }
    public string? RuntimeName { get; set; }
    public TsAccessModifier AccessModifier { get; set; }
    // RT-97: the type as written, for StrictAssignability; null when it cannot be compared. The
    // signature its initial function writes, if any, has to fit it as well.
    internal TsType? Exact { get; set; }
    internal TsFunctionType? ExactInitialValue { get; set; }
    internal bool IsOptional => Exact is TsUnionType union && union.Types.Contains(TsType.Undefined);

    internal void CopyExactType(TsField? declared)
    {
        Exact = declared?.Exact;
        ExactInitialValue = declared?.ExactInitialValue;
    }

    public TsField(string name, TsType type)
    {
        Name = name;
        Type = type;
    }
}

public sealed class TsProperty
{
    public string Name { get; }
    public TsType Type { get; }
    public bool IsReadonly { get; set; }
    public bool IsStatic { get; set; }
    public bool IsAbstract { get; set; }
    public bool IsPrivateName { get; set; }
    public bool HasGetter { get; set; }
    public bool HasSetter { get; set; }
    public string? GetterName { get; set; }
    public string? SetterName { get; set; }
    public string? RuntimeName { get; set; }
    public string? DeclaringClassName { get; set; }
    public TsAccessModifier AccessModifier { get; set; }
    // RT-97: for an interface property, its type as written and whether it is declared with `?`.
    internal TsType? Exact { get; set; }
    internal bool IsOptional { get; set; }

    public TsProperty(string name, TsType type)
    {
        Name = name;
        Type = type;
    }

    /// <summary>RT-38: this property with its type seen through a base map (same instance when nothing changes).</summary>
    internal TsProperty WithMap(IReadOnlyDictionary<string, TsType> map)
    {
        if (map.Count == 0) return this;
        var type = TsType.Substitute(Type, map);
        if (ReferenceEquals(type, Type)) return this;
        return new TsProperty(Name, type)
        {
            IsReadonly = IsReadonly, IsStatic = IsStatic, IsAbstract = IsAbstract, IsPrivateName = IsPrivateName,
            HasGetter = HasGetter, HasSetter = HasSetter, GetterName = GetterName, SetterName = SetterName,
            RuntimeName = RuntimeName, DeclaringClassName = DeclaringClassName, AccessModifier = AccessModifier,
            // An exact type names no type parameter, so no map changes it.
            Exact = Exact, IsOptional = IsOptional
        };
    }
}

public sealed class TsMethod
{
    internal object? ManagedDeclaration { get; init; }
    internal bool HasManagedBody { get; set; }
    // RT-97: a class method declared `name?(...)`.
    internal bool IsOptionalSignature { get; init; }
    // RT-97: the signature as written, for StrictAssignability; null when it cannot be compared.
    internal TsFunctionType? Exact { get; set; }
    public string Name { get; }
    public TsType ReturnType { get; }
    public List<TsTypeParameter> TypeParameters { get; } = new();
    public List<TsParameter> Parameters { get; }
    public bool IsStatic { get; set; }
    public bool IsAsync { get; set; }
    public bool IsAbstract { get; set; }
    public bool IsPrivateName { get; set; }
    public string? RuntimeName { get; set; }
    public TsAccessModifier AccessModifier { get; set; }

    public TsMethod(string name, TsType returnType, List<TsParameter> parameters)
    {
        Name = name;
        ReturnType = returnType;
        Parameters = parameters;
    }

    /// <summary>RT-38: this method with parameter and return types seen through a base map; its own type parameters shadow the map.</summary>
    internal TsMethod WithMap(IReadOnlyDictionary<string, TsType> map)
    {
        if (map.Count == 0) return this;
        if (TypeParameters.Count > 0 && TypeParameters.Any(p => map.ContainsKey(p.Name)))
        {
            var shadowed = new Dictionary<string, TsType>(map, StringComparer.Ordinal);
            foreach (var p in TypeParameters) shadowed.Remove(p.Name);
            map = shadowed;
            if (map.Count == 0) return this;
        }
        var copy = new TsMethod(Name, TsType.Substitute(ReturnType, map), Parameters.Select(p => new TsParameter(p.Name, TsType.Substitute(p.Type, map))
        {
            HasDefault = p.HasDefault, DefaultValue = p.DefaultValue, IsRest = p.IsRest
        }).ToList())
        {
            ManagedDeclaration = ManagedDeclaration, HasManagedBody = HasManagedBody, IsStatic = IsStatic, IsAsync = IsAsync,
            IsOptionalSignature = IsOptionalSignature, Exact = Exact,
            IsAbstract = IsAbstract, IsPrivateName = IsPrivateName, RuntimeName = RuntimeName, AccessModifier = AccessModifier
        };
        copy.TypeParameters.AddRange(TypeParameters);
        return copy;
    }
}

public sealed class TsIndexSignature
{
    public TsType KeyType { get; }
    public TsType ValueType { get; }
    public bool IsReadonly { get; set; }

    public TsIndexSignature(TsType keyType, TsType valueType)
    {
        KeyType = keyType;
        ValueType = valueType;
    }
}

public sealed class TsParameter
{
    public string Name { get; }
    public TsType Type { get; }
    public bool HasDefault { get; set; }
    public object? DefaultValue { get; set; }
    public bool IsRest { get; set; }

    public TsParameter(string name, TsType type)
    {
        Name = name;
        Type = type;
    }
}

public sealed class TsEnumMember
{
    public string Name { get; }
    public int Value { get; set; }

    public TsEnumMember(string name, int value)
    {
        Name = name;
        Value = value;
    }
}

public enum TsAccessModifier
{
    Public,
    Private,
    Protected,
    Internal,
}
