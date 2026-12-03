namespace TypeSharp.IR;

internal enum ExitKind { Return, ReturnVoid, Break, Continue }

internal enum TryPhase { Body, Catch }

/// <summary>RT-73: compile-time state of a try statement while its body or catch block is generated.</summary>
internal sealed class TryExitContext
{
    public bool HasCatch;
    public bool HasFinally;
    public TryPhase Phase;

    /// <summary>Handlers of this statement still installed at the current point.</summary>
    public int ActiveHandlers => Phase == TryPhase.Body ? 1 : 0;
}
