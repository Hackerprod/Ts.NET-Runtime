namespace TypeSharp.IR;

internal enum ExitKind { Return, ReturnVoid, Break, Continue }

/// <summary>Values of the completion-kind slot of a try/finally: how the finally was entered.</summary>
internal static class ExitKinds
{
    public const int Normal = 0;
    public const int Throw = 1;
    public const int FirstExit = 2;
}

internal enum TryPhase { Body, Catch }

internal readonly record struct PendingExit(ExitKind Kind, int Target);

/// <summary>RT-73: compile-time state of a try statement while its body or catch block is generated.</summary>
internal sealed class TryExitContext
{
    public bool HasCatch;
    public bool HasFinally;
    public BasicBlock? Finally;
    public TryPhase Phase;
    // try/catch/finally: a second handler covers the catch block, so a throw there still runs the finally.
    public bool CatchProtected;
    // Completion record (kind + value slots), used when an exit leaves the try or catch block: the finally is
    // emitted once and dispatches on how it was entered.
    public bool UsesCompletion;
    public int KindSlot = -1;
    public int ValueSlot = -1;
    public readonly List<PendingExit> Exits = new();

    /// <summary>Handlers of this statement still installed at the current point.</summary>
    public int ActiveHandlers => (Phase == TryPhase.Body ? 1 : 0) + (CatchProtected ? 1 : 0);
}
