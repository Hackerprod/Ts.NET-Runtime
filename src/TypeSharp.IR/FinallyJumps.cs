using TypeSharp.Semantics.Binder;

namespace TypeSharp.IR;

/// <summary>
/// RT-73: syntactic test for a finally body that can jump out of itself (return, or a
/// break/continue whose target lies outside the block). Only represented statements are
/// walked; lifted lambdas and class members are independent activations.
/// </summary>
internal static class FinallyJumps
{
    public static bool Leaves(BoundNode? block) => block is not null && Visit(block, 0, 0, new HashSet<string>(StringComparer.Ordinal));

    private static bool Visit(BoundNode node, int loops, int breakables, HashSet<string> labels)
    {
        switch (node)
        {
            case BoundReturnStatement:
                return true;
            case BoundBreakStatement leave:
                return leave.Label is { } bl ? !labels.Contains(bl) : breakables == 0;
            case BoundContinueStatement repeat:
                return repeat.Label is { } cl ? !labels.Contains(cl) : loops == 0;
            case BoundBlockStatement block:
                return block.Statements.Any(s => Visit(s, loops, breakables, labels));
            case BoundIfStatement branch:
                return Visit(branch.ThenBranch, loops, breakables, labels)
                    || (branch.ElseBranch is not null && Visit(branch.ElseBranch, loops, breakables, labels));
            case BoundForStatement loop: return Visit(loop.Body, loops + 1, breakables + 1, labels);
            case BoundWhileStatement loop: return Visit(loop.Body, loops + 1, breakables + 1, labels);
            case BoundDoWhileStatement loop: return Visit(loop.Body, loops + 1, breakables + 1, labels);
            case BoundSwitchStatement sw:
                return sw.Clauses.Any(c => c.Statements.Any(s => Visit(s, loops, breakables + 1, labels)));
            case BoundLabelledStatement label:
            {
                bool added = labels.Add(label.Label);
                try { return Visit(label.Statement, loops, breakables, labels); }
                finally { if (added) labels.Remove(label.Label); }
            }
            case BoundTryStatement t:
                return Visit(t.TryBlock, loops, breakables, labels)
                    || (t.CatchBlock is not null && Visit(t.CatchBlock, loops, breakables, labels))
                    || (t.FinallyBlock is not null && Visit(t.FinallyBlock, loops, breakables, labels));
            default:
                return false;
        }
    }
}
