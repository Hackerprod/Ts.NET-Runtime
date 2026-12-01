using System.Buffers;
using System.Text;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

internal static class NativeTextEncoder
{
    // Conservative retained storage for the sealed wrapper (including the
    // interpreter/context references), and for the result wrapper + array
    // header. Array payload is additionally rounded up to eight bytes.
    internal const long EncoderBytes = 96;
    private const long ResultOverhead = 96;

    private sealed class EncoderValue(Interpreter owner, object execution) : TsValue
    {
        public override TsValueType ValueType => TsValueType.Object;
        public override object? RawValue => null;
        public bool BelongsTo(Interpreter current, ExecutionContext context) =>
            ReferenceEquals(owner, current) && ReferenceEquals(execution, context.TextEncoderIdentity);
    }

    internal static TsValue Construct(Interpreter owner, ExecutionContext context)
    {
        EnsureLive(context);
        Charge(context, 1);
        Reserve(context, EncoderBytes);
        try
        {
            context.CheckCancellation();
            var value = new EncoderValue(owner, context.TextEncoderIdentity);
            context.CheckCancellation();
            context.Heap.AccountTextEncoderBytes(EncoderBytes);
            return value;
        }
        finally
        {
            context.PendingUint8ArrayBytes -= EncoderBytes;
        }
    }

    // A null managed argument denotes omission; an explicit script value is
    // always a non-null TsValue and must be a genuine primitive string.
    internal static TsUint8ArrayValue Encode(Interpreter owner, ExecutionContext context,
        TsValue receiver, TsValue? argument)
    {
        EnsureLive(context);
        if (receiver is not EncoderValue encoder || !encoder.BelongsTo(owner, context))
            throw Uint8ArrayOperations.ScriptError("TypeError", "Invalid TextEncoder receiver");
        string text = argument switch
        {
            null => string.Empty,
            TsStringValue value => value.Value,
            _ => throw Uint8ArrayOperations.ScriptError("TypeError", "TextEncoder.encode requires a primitive string")
        };

        Charge(context, 1);
        long byteCount = 0;
        for (int offset = 0; offset < text.Length;)
        {
            var scalar = Decode(text.AsSpan(offset), out int consumed);
            Charge(context, consumed);
            byteCount += scalar.Utf8SequenceLength;
            offset += consumed;
        }
        if (byteCount > Array.MaxLength)
            throw MemoryLimit();

        long retained = ResultOverhead + ((byteCount + 7) & ~7L);
        Reserve(context, retained);
        try
        {
            context.CheckCancellation();
            var backing = new byte[(int)byteCount];
            int written = 0;
            for (int offset = 0; offset < text.Length;)
            {
                var scalar = Decode(text.AsSpan(offset), out int consumed);
                Charge(context, consumed + scalar.Utf8SequenceLength);
                written += scalar.EncodeToUtf8(backing.AsSpan(written));
                offset += consumed;
            }
            context.CheckCancellation();
            var value = new TsUint8ArrayValue(backing);
            context.CheckCancellation();
            context.Heap.AccountTextEncoderBytes(retained);
            return value;
        }
        finally
        {
            context.PendingUint8ArrayBytes -= retained;
        }
    }

    private static Rune Decode(ReadOnlySpan<char> chars, out int consumed)
    {
        if (Rune.DecodeFromUtf16(chars, out Rune scalar, out consumed) == OperationStatus.Done)
            return scalar;
        // Consume one malformed code unit. Both passes use this exact rule.
        consumed = 1;
        return Rune.ReplacementChar;
    }

    private static void EnsureLive(ExecutionContext context)
    {
        if (context.IsDisposed)
            throw Uint8ArrayOperations.ScriptError("TypeError", "TextEncoder requires a live execution");
        context.CheckCancellation();
    }

    private static void Charge(ExecutionContext context, long count)
    {
        context.CheckCancellation();
        long used = context.InstructionCount;
        long limit = context.Limits.MaximumInstructions;
        if (used < 0 || used > limit || count > limit - used)
            throw new InvalidOperationException("Execution limit exceeded");
        context.InstructionCount = used + count;
    }

    private static void Reserve(ExecutionContext context, long bytes)
    {
        context.CheckCancellation();
        long remaining = Math.Min(context.Heap.MaxBytes, context.Limits.MaximumMemoryBytes);
        remaining = Deduct(remaining, context.Heap.LogicalBytes);
        remaining = Deduct(remaining, context.PendingNativeStringBytes);
        remaining = Deduct(remaining, context.PendingBigIntBytes);
        remaining = Deduct(remaining, context.PendingUint8ArrayBytes);
        _ = Deduct(remaining, bytes);
        context.PendingUint8ArrayBytes += bytes;
    }

    private static long Deduct(long remaining, long bytes) =>
        bytes < 0 || remaining < bytes ? throw MemoryLimit() : remaining - bytes;

    private static Exception MemoryLimit() =>
        Uint8ArrayOperations.ScriptError("RangeError", "TextEncoder allocation exceeds the memory limit");
}
