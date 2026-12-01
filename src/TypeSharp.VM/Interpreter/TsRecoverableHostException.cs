namespace TypeSharp.VM.Interpreter;

/// <summary>
/// Marks a known recoverable failure originating in a registered synchronous host callback.
/// Do not use this marker to wrap arbitrary exceptions, VM failures, cancellation, or limits.
/// </summary>
public sealed class TsRecoverableHostException : Exception
{
    public TsRecoverableHostException() { }
}
