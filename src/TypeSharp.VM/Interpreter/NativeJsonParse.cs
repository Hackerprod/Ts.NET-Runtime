using System.Text;
using System.Text.Json;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

internal static class NativeJsonParse
{
    internal const string Name = "JSON::parse";
    private const int MaxInputUnits = 1_048_576;
    private const int MaxDepth = 64;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        MaxDepth = MaxDepth + 1,
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
    };

    internal static TsValue Standalone(TsValue[] args)
    {
        var limits = new VMRuntimeLimits();
        using var context = new ExecutionContext(limits, new TsHeap(limits.MaximumMemoryBytes));
        return Parse(args, context);
    }

    internal static TsValue Parse(TsValue[] args, ExecutionContext context, bool trackObjectKeys = false)
    {
        context.CheckCancellation();
        if (args.Length == 0 || args[0] is not TsStringValue input)
            throw Builtins.ArrayScriptError("TypeError", "JSON.parse requires a primitive string");
        if (input.Value.Length > MaxInputUnits)
            throw Limit();

        using var parser = new Parser(context, trackObjectKeys);
        parser.Reserve(512); // Reader/options, root frame, and bounded reader depth bookkeeping.
        parser.ChargeInput(input.Value.Length);
        int byteCount;
        try { byteCount = StrictUtf8.GetByteCount(input.Value); }
        catch (EncoderFallbackException) { throw InvalidDocument(); }
        parser.Reserve(24L + byteCount);
        parser.ChargeInput(input.Value.Length);
        var bytes = new byte[byteCount];
        StrictUtf8.GetBytes(input.Value.AsSpan(), bytes);

        var reader = new Utf8JsonReader(bytes, ReaderOptions);
        parser.ChargeInput(byteCount);
        if (!parser.Read(ref reader)) throw InvalidDocument();
        parser.ValidateValue(ref reader);
        if (parser.Read(ref reader)) throw InvalidDocument();

        reader = new Utf8JsonReader(bytes, ReaderOptions);
        parser.ChargeInput(byteCount);
        parser.Read(ref reader);
        TsValue result = parser.Materialize(ref reader);
        context.CheckCancellation();
        return result;
    }

    private static TsThrownException InvalidDocument() =>
        Builtins.ArrayScriptError("SyntaxError", "Invalid JSON document");

    private static TsThrownException Limit() =>
        Builtins.ArrayScriptError("RangeError", "JSON.parse exceeds supported limits");

    private sealed class Parser(ExecutionContext context, bool trackObjectKeys) : IDisposable
    {
        private long _reserved;
        private int[] _arrayCounts = [];
        private int _arrays;
        private int _nextArray;

        // Like other synchronous native work, this operation owns only its delta.
        // No callbacks occur between reserving scratch and releasing it.
        internal void Reserve(long bytes)
        {
            CheckSpace(bytes);
            context.PendingNativeStringBytes += bytes;
            _reserved += bytes;
        }

        private void Release(long bytes)
        {
            context.PendingNativeStringBytes -= bytes;
            _reserved -= bytes;
        }

        public void Dispose() => Release(_reserved);

        private void CheckSpace(long additional)
        {
            context.CheckCancellation();
            long ceiling = Math.Min(context.Heap.MaxBytes, context.Limits.MaximumMemoryBytes);
            long live = context.Heap.LogicalBytes;
            long pending = checked(context.PendingNativeStringBytes +
                context.PendingBigIntBytes + context.PendingUint8ArrayBytes);
            if (live > ceiling || pending > ceiling - live || additional > ceiling - live - pending)
                throw Limit();
        }

        private void Retain(long bytes)
        {
            CheckSpace(bytes);
            context.Heap.AccountJsonParsePayload(bytes);
        }

        internal void ChargeInput(int length)
        {
            // Each encoding or reader traversal charges even a single large token.
            // Token transitions separately charge through the existing VM budget.
            for (int left = length; left > 0; left -= 256)
                Charge(Math.Min(256, left));
        }

        private void Charge(int work)
        {
            context.CheckCancellation();
            long used = context.InstructionCount;
            long ceiling = context.Limits.MaximumInstructions;
            if (used > ceiling || work > ceiling - used)
                throw new InvalidOperationException("Execution limit exceeded");
            context.InstructionCount = used + work;
        }

        internal bool Read(ref Utf8JsonReader reader)
        {
            Charge(1);
            try { return reader.Read(); }
            catch (JsonException) { throw InvalidDocument(); }
        }

        private int OpenArray()
        {
            // Capacity grows only with actual arrays, is bounded by the input,
            // and accounts for both buffers while a replacement is being copied.
            if (_arrays == _arrayCounts.Length)
            {
                int capacity = _arrays == 0 ? 4 : _arrays * 2;
                if (capacity > MaxInputUnits * 2) throw Limit();
                Reserve(24L + sizeof(int) * (long)capacity);
                var replacement = new int[capacity];
                _arrayCounts.CopyTo(replacement, 0);
                int previous = _arrayCounts.Length;
                _arrayCounts = replacement;
                if (previous != 0) Release(24L + sizeof(int) * (long)previous);
            }
            return _arrays++;
        }

        private string Decode(ref Utf8JsonReader reader)
        {
            if (reader.TokenType is not (JsonTokenType.String or JsonTokenType.PropertyName))
                throw InvalidDocument();
            // The input was strictly transcoded. Escapes can still encode invalid
            // UTF-16. GetString signals those decoder failures here, not in Read.
            // The bound includes decoded UTF-16 and temporary unescaping storage.
            long scratch = 128L + 8L * reader.ValueSpan.Length;
            Reserve(scratch);
            try { return reader.GetString()!; }
            catch (InvalidOperationException) { throw InvalidDocument(); }
            finally { Release(scratch); }
        }

        internal void ValidateValue(ref Utf8JsonReader reader)
        {
            // Each child and field consumes at least one input byte; counts and
            // validation work are bounded by the input and charged per token.
            switch (reader.TokenType)
            {
                case JsonTokenType.StartArray:
                case JsonTokenType.StartObject:
                {
                    if (reader.CurrentDepth >= MaxDepth) throw Limit();
                    bool array = reader.TokenType == JsonTokenType.StartArray;
                    int slot = array ? OpenArray() : -1;
                    int count = 0;
                    var end = array ? JsonTokenType.EndArray : JsonTokenType.EndObject;
                    Reserve(128);
                    try
                    {
                        while (Read(ref reader) && reader.TokenType != end)
                        {
                            if (!array)
                            {
                                if (reader.TokenType != JsonTokenType.PropertyName) throw InvalidDocument();
                                _ = Decode(ref reader);
                                if (!Read(ref reader)) throw InvalidDocument();
                            }
                            ValidateValue(ref reader);
                            count++;
                        }
                        if (reader.TokenType != end) throw InvalidDocument();
                        if (array) _arrayCounts[slot] = count;
                    }
                    finally { Release(128); }
                    return;
                }
                case JsonTokenType.String:
                    _ = Decode(ref reader);
                    return;
                case JsonTokenType.Number:
                case JsonTokenType.True:
                case JsonTokenType.False:
                case JsonTokenType.Null:
                    return;
                default:
                    throw InvalidDocument();
            }
        }

        internal TsValue Materialize(ref Utf8JsonReader reader)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartArray:
                {
                    int length = _arrayCounts[_nextArray++];
                    Reserve(128);
                    try
                    {
                        CheckSpace(64L + 8L * length + 24);
                        TsArray array = context.Heap.AllocateArray(length);
                        Retain(24); // TsArrayValue wrapper, not the charged element storage.
                        for (int i = 0; i < length; i++)
                        {
                            Read(ref reader);
                            array.Add(Materialize(ref reader));
                        }
                        Read(ref reader); // EndArray from the validated traversal.
                        return new TsArrayValue(array);
                    }
                    finally { Release(128); }
                }
                case JsonTokenType.StartObject:
                {
                    Reserve(128);
                    try
                    {
                        CheckSpace(128 + 24);
                        TsObject obj = context.Heap.AllocateObject("Object");
                        Retain(24);
                        if (trackObjectKeys) obj.AttachOrdinaryObjectKeys(context);
                        while (Read(ref reader) && reader.TokenType != JsonTokenType.EndObject)
                        {
                            string key = Decode(ref reader);
                            long keyBytes = 24L + 2L * key.Length;
                            // The key is live across child evaluation. Transfer its
                            // reservation to the heap only if this is its first slot.
                            Reserve(keyBytes);
                            try
                            {
                                Read(ref reader);
                                TsValue value = Materialize(ref reader);
                                if (!obj.Fields.ContainsKey(key))
                                {
                                    // Conservative per-slot charge for Dictionary
                                    // growth, including overlapping old/new buffers.
                                    Retain(192);
                                    context.Heap.AccountJsonParsePayload(keyBytes);
                                }
                                obj.SetField(key, value, context);
                            }
                            finally { Release(keyBytes); }
                        }
                        return TsValue.FromObject(obj);
                    }
                    finally { Release(128); }
                }
                case JsonTokenType.String:
                {
                    string text = Decode(ref reader);
                    Retain(48L + 2L * text.Length);
                    return TsValue.FromString(text);
                }
                case JsonTokenType.Number:
                    Retain(24);
                    if (reader.TryGetInt64(out var exact) && (exact > 9007199254740992L || exact < -9007199254740992L))
                        return TsValue.FromInt64(exact);
                    return TsValue.FromFloat64(reader.GetDouble());
                case JsonTokenType.True:
                case JsonTokenType.False:
                    Retain(24);
                    return TsValue.FromBool(reader.TokenType == JsonTokenType.True);
                case JsonTokenType.Null:
                    return TsValue.Null;
                default:
                    throw InvalidDocument();
            }
        }
    }
}
