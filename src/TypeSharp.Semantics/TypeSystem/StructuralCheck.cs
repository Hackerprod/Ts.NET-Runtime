using System.Runtime.CompilerServices;

namespace TypeSharp.Semantics.TypeSystem;

// The check of a type against the members of an interface comes back, for recursive types, to a
// pair it is already checking. That pair is assumed to hold there, as in TypeScript. When a pair
// fails, what was found to hold while it was assumed is forgotten; a failure holds whatever was
// assumed. Both are remembered until the outermost check ends, so that mutually recursive types are
// not walked once per path.
internal static class StructuralCheck
{
    private readonly record struct Pair(TsType Source, TsInterfaceType Target, bool Declared)
    {
        // Identity: types compare by name, and two types of one name are two questions.
        public bool Equals(Pair other) => ReferenceEquals(Source, other.Source) &&
            ReferenceEquals(Target, other.Target) && Declared == other.Declared;

        public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(Source),
            RuntimeHelpers.GetHashCode(Target), Declared);
    }

    private sealed class Query
    {
        internal readonly Dictionary<Pair, bool> Answers = new();
        // The pairs answered true, in the order they were entered.
        internal readonly List<Pair> Holding = new();
    }

    [ThreadStatic] private static Query? _running;

    // `declared` tells apart the two checks that can ask about the same types.
    internal static bool Run(TsType source, TsInterfaceType target, bool declared,
        Func<TsType, TsInterfaceType, bool> check)
    {
        var outermost = _running == null;
        var query = _running ??= new Query();
        try
        {
            var pair = new Pair(source, target, declared);
            if (query.Answers.TryGetValue(pair, out bool known))
                return known;
            int mark = query.Holding.Count;
            query.Answers.Add(pair, true);
            query.Holding.Add(pair);
            bool holds = check(source, target);
            if (!holds)
            {
                for (int i = mark; i < query.Holding.Count; i++)
                    query.Answers.Remove(query.Holding[i]);
                query.Holding.RemoveRange(mark, query.Holding.Count - mark);
                query.Answers[pair] = false;
            }
            return holds;
        }
        finally
        {
            if (outermost)
                _running = null;
        }
    }
}
