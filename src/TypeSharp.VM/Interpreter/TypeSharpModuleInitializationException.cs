namespace TypeSharp.VM.Interpreter;

/// <summary>
/// A call into module state whose initialization failed or was interrupted. The initializers are not run again:
/// their effects cannot be repeated or undone, and the globals are only partly assigned. The call that failed
/// received the original exception; every later one receives this, with the original in
/// <see cref="Exception.InnerException"/>.
/// </summary>
public sealed class TypeSharpModuleInitializationException : InvalidOperationException
{
    internal TypeSharpModuleInitializationException(string initializerName, int? generationId, Exception cause)
        : base("Module initialization failed or was interrupted, so this module state cannot be used again. Cause: " +
            cause.Message, cause)
    {
        InitializerName = initializerName;
        GenerationId = generationId;
    }

    /// <summary>The bytecode function of the module initializer that failed.</summary>
    public string InitializerName { get; }

    /// <summary>The generation of a hosted runtime; null for a context of the engine used directly.</summary>
    public int? GenerationId { get; }
}
