using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace TypeSharp.Semantics.TypeSystem;

internal enum StructuralQuestion { Compatible, Declared }

// A check that would go deeper than the stack of the thread and the one added to it allow.
internal sealed class StructuralDepthException(TsType source, TsInterfaceType target)
    : Exception($"Excessive stack depth comparing types '{source.Name}' and '{target.Name}'");

// The check of a type against the members of an interface comes back, for recursive types, to a
// pair it is already checking. That pair is assumed to hold there, as in TypeScript. When a pair
// fails, what was found to hold while it was assumed is forgotten; a failure holds whatever was
// assumed. Both are remembered until the outermost check ends, so that mutually recursive types are
// not walked once per path. A check that runs out of stack goes on, once, on a thread with more.
internal static class StructuralCheck
{
    private const int AddedStackBytes = 16 * 1024 * 1024;

    private readonly record struct Pair(TsType Source, TsInterfaceType Target, StructuralQuestion Question)
    {
        // Identity: types compare by name, and two types of one name are two questions.
        public bool Equals(Pair other) => ReferenceEquals(Source, other.Source) &&
            ReferenceEquals(Target, other.Target) && Question == other.Question;

        public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(Source),
            RuntimeHelpers.GetHashCode(Target), Question);
    }

    private sealed class Query
    {
        internal readonly Dictionary<Pair, bool> Answers = new();
        // The pairs answered true, in the order they were entered.
        internal readonly List<Pair> Holding = new();
        internal bool OnAddedStack;
    }

    [ThreadStatic] private static Query? _running;

    // `question` tells apart the checks that can ask about the same types.
    internal static bool Run(TsType source, TsInterfaceType target, StructuralQuestion question,
        Func<TsType, TsInterfaceType, bool> check)
    {
        var outermost = _running == null;
        var query = _running ??= new Query();
        try
        {
            var pair = new Pair(source, target, question);
            if (query.Answers.TryGetValue(pair, out bool known))
                return known;
            if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
                return query.OnAddedStack
                    ? throw new StructuralDepthException(source, target)
                    : RunOnAddedStack(query, source, target, question, check);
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

    // The calling thread waits, so the query is still used by one thread at a time.
    private static bool RunOnAddedStack(Query query, TsType source, TsInterfaceType target,
        StructuralQuestion question, Func<TsType, TsInterfaceType, bool> check)
    {
        bool holds = false;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            _running = query;
            try
            {
                holds = Run(source, target, question, check);
            }
            catch (Exception e)
            {
                failure = ExceptionDispatchInfo.Capture(e);
            }
        }, AddedStackBytes) { IsBackground = true };
        query.OnAddedStack = true;
        try
        {
            thread.Start();
            thread.Join();
        }
        finally
        {
            query.OnAddedStack = false;
        }
        failure?.Throw();
        return holds;
    }
}
