namespace TypeSharp.Semantics.TypeSystem;

// RT-97: whether a class field can stand for a method. It is asked only about the types the binder
// built from the annotations as written (`Exact`), which keep `null` apart from `undefined`; a
// member without one fits nothing. Every answer of yes is one tsc gives too. With `subtype` the
// question is the one tsc asks in the first pass over a set of overloads, where `any` fits only
// `any` and `unknown`, and an optional member cannot be left out.
internal static class StrictAssignability
{
    // How many times this thread found a class to fit an interface through a field, and how many of
    // those it is not a subtype of the interface.
    [ThreadStatic] internal static int FieldMatches;
    [ThreadStatic] internal static int FieldMatchesBelowSubtype;

    internal static bool IsAssignable(TsType source, TsType target, bool subtype = false)
    {
        if (ReferenceEquals(source, target) || source is TsNeverType || target is TsAnyType or TsUnknownType)
            return true;
        if (source is TsAnyType)
            return !subtype && target is not TsNeverType;
        if (source is TsUnionType sources)
            return sources.Types.All(member => IsAssignable(member, target, subtype));
        if (target is TsUnionType targets)
            return targets.Types.Any(member => IsAssignable(source, member, subtype));
        return target switch
        {
            TsPrimitiveType => source.Equals(target) ||
                source is TsLiteralType literal && literal.BaseType.Equals(target),
            TsLiteralType or TsNullType or TsUndefinedType => source.Equals(target),
            TsArrayType array => source is TsArrayType from && (array.IsReadonly || !from.IsReadonly) &&
                IsAssignable(from.ElementType, array.ElementType, subtype),
            TsPromiseType promise => source is TsPromiseType from &&
                IsAssignable(from.ElementType, promise.ElementType, subtype),
            TsFunctionType function => source is TsFunctionType from && IsFunctionAssignable(from, function, subtype),
            TsClassType cls => source is TsClassType from && Derives(from, cls),
            TsInterfaceType iface => source is TsClassType or TsInterfaceType && Satisfies(source, iface, subtype),
            _ => false
        };
    }

    // Parameters in one direction only, also where tsc compares those of a method in both.
    private static bool IsFunctionAssignable(TsFunctionType source, TsFunctionType target, bool subtype)
    {
        for (int i = 0; i < source.Parameters.Count; i++)
        {
            var parameter = source.Parameters[i];
            if (i >= target.Parameters.Count)
            {
                if (!parameter.HasDefault)
                    return false;
            }
            else if (!IsAssignable(Passed(target.Parameters[i]), Passed(parameter), subtype))
                return false;
        }
        return target.ReturnType.Equals(TsType.Void) || IsAssignable(source.ReturnType, target.ReturnType, subtype);
    }

    private static TsType Passed(TsParameter parameter) => parameter.HasDefault
        ? new TsUnionType([parameter.Type, TsType.Undefined])
        : parameter.Type;

    internal static bool Satisfies(TsType source, TsInterfaceType target, bool subtype = false) => subtype
        ? StructuralCheck.Run(source, target, StructuralQuestion.Subtype, (s, t) => SatisfiesMembers(s, t, true))
        : StructuralCheck.Run(source, target, StructuralQuestion.Strict, (s, t) => SatisfiesMembers(s, t, false));

    private static bool SatisfiesMembers(TsType source, TsInterfaceType target, bool subtype)
    {
        // A type whose members are all optional takes only a source that has one of them.
        bool anyMember = false, allOptional = true, shared = false;
        foreach (var (declaring, _) in target.Bases())
        {
            if (!declaring.IsExact)
                return false;
            foreach (var required in declaring.Properties.Values)
            {
                anyMember = true;
                allOptional &= required.IsOptional;
                bool present = Declares(source, required.Name);
                shared |= present;
                if (required.Exact == null || !(present
                        ? HasMember(source, required.Name, required.Exact, required.IsOptional, subtype)
                        : required.IsOptional && !subtype))
                    return false;
            }
            foreach (var required in declaring.Methods.Values)
            {
                anyMember = true;
                allOptional = false;
                if (required.Exact == null || !HasMember(source, required.Name, required.Exact, false, subtype))
                    return false;
            }
        }
        return !anyMember || !allOptional || shared;
    }

    private static bool Declares(TsType source, string name)
    {
        if (source is TsInterfaceType iface)
            return iface.TryFindProperty(name, out _) || iface.TryFindMethod(name, out _);
        var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);
        for (var current = source as TsClassType; current != null && seen.Add(current); current = current.BaseType)
            if (current.Fields.ContainsKey(name) || current.Methods.ContainsKey(name) ||
                current.Properties.ContainsKey(name))
                return true;
        return false;
    }

    // The nearest public instance member of the name, which an accessor never is here.
    private static bool HasMember(TsType source, string name, TsType required, bool optional, bool subtype)
    {
        if (source is TsInterfaceType iface)
        {
            if (iface.TryFindProperty(name, out var property))
                return Fits(property.Exact, property.IsOptional);
            return iface.TryFindMethod(name, out var signature) && Fits(signature.Exact, false);
        }
        var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);
        for (var current = source as TsClassType; current != null && seen.Add(current); current = current.BaseType)
        {
            if (current.Fields.TryGetValue(name, out var field) && !field.IsStatic)
                return Fits(Comparable(field), field.IsOptional);
            if (current.Methods.TryGetValue(name, out var method) && !method.IsStatic)
                return Fits(method.Exact, false);
            if (current.Properties.TryGetValue(name, out var accessor) && !accessor.IsStatic)
                return false;
        }
        return false;

        bool Fits(TsType? exact, bool mayBeAbsent) =>
            exact != null && (optional || !mayBeAbsent) && IsAssignable(exact, required, subtype);
    }

    // The type of a field that can be compared: asked late, when the types it names are complete.
    internal static TsType? Comparable(TsField field) =>
        field.ExactInitialValue == null || field.Exact != null && IsAssignable(field.ExactInitialValue, field.Exact)
            ? field.Exact
            : null;

    private static bool Derives(TsClassType source, TsClassType target)
    {
        var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);
        for (var current = source; current != null && seen.Add(current); current = current.BaseType)
            if (ReferenceEquals(current, target))
                return true;
        return false;
    }
}
