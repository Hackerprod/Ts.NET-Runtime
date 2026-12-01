using System.Runtime.CompilerServices;
using TypeSharp.IR;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

public sealed partial class Interpreter
{
    // Keys are the actual installed/executing image. Values do not point back
    // to the module, and arrays contain only primitive values or the raw sibling.
    private readonly ConditionalWeakTable<BytecodeModule, TemplateImage> _templateImages = new();
    private readonly object _templatePublication = new();
    private sealed class TemplateImage
    {
        internal readonly Dictionary<(BytecodeFunction, int), TsArrayValue> Sites = new();
    }

    private TsArrayValue GetTemplateObject(BytecodeModule module, BytecodeFunction function,
        int opcodeOffset, string descriptor, ExecutionContext context)
    {
        lock (_templatePublication)
        {
            var key = (function, opcodeOffset);
            if (_templateImages.TryGetValue(module, out var image) && image.Sites.TryGetValue(key, out var hit))
                return hit;

            void Poll() => context.CheckCancellation();
            void DecodeWork() { context.IncrementInstruction(); Poll(); }
            if (!TemplateDescriptor.TryInspect(descriptor, out var shape, Poll))
                throw new BytecodeVerificationException("Invalid template descriptor");

            // Conservative logical accounting, not exact CLR accounting. Include
            // both dense stores and wrappers, copied units, ASCII backing estimate,
            // site metadata and in-flight decode bookkeeping. No callbacks run.
            long permanent = 512L + 96L * shape.Slots + 2L * shape.Units + 2L * descriptor.Length;
            const long scratch = 512;
            var limit = Math.Min(_heap.MaxBytes, context.Limits.MaximumMemoryBytes);
            var pending = checked(context.PendingNativeStringBytes + context.PendingUint8ArrayBytes);
            if (_heap.LogicalBytes > limit - permanent - scratch - pending)
                throw new InvalidOperationException("Memory limit exceeded while acquiring template object");
            _heap.AccountTemplateBytes(permanent + scratch);
            bool committed = false;
            try
            {
                var raw = new TsValue[shape.Slots];
                var cooked = new TsValue[shape.Slots];
                int cursor = 8;
                for (int i = 0; i < shape.Slots; i++)
                {
                    Poll();
                    context.IncrementInstruction();
                    raw[i] = TsValue.FromString(TemplateDescriptor.DecodeText(descriptor, ref cursor, DecodeWork));
                    cooked[i] = descriptor[cursor++] == '0' ? TsValue.Void :
                        TsValue.FromString(TemplateDescriptor.DecodeText(descriptor, ref cursor, DecodeWork));
                }
                var pair = TsArray.CreateFrozenTemplate(cooked, _heap, TsArray.CreateFrozenTemplate(raw, _heap));
                Poll();
                if (image == null)
                {
                    image = new TemplateImage();
                    image.Sites.Add(key, pair);
                    _templateImages.Add(module, image);
                }
                else image.Sites.Add(key, pair);
                committed = true;
                return pair;
            }
            finally
            {
                _heap.AccountTemplateBytes(committed ? -scratch : -scratch - permanent);
            }
        }
    }

    private static string TemplatePropertyKey(TsValue value) => value switch
    {
        TsFloat32Value { Value: 0 } or TsFloat64Value { Value: 0 } => "0",
        _ => ToPropertyKey(value)
    };

    private static bool HasTemplateProperty(TsArray array, string key) =>
        key == "length" || (key == "raw" && array.TemplateRaw != null) ||
        (TryObjectRestIndex(key, out int index) && index < array.Count);

    private static TsValue ReadTemplateProperty(TsArray array, string key) => key switch
    {
        "length" => TsValue.FromInt32(array.Count),
        "raw" when array.TemplateRaw is { } raw => raw,
        _ when TryObjectRestIndex(key, out int index) => array.Get(index),
        _ => TsValue.Void
    };

    private static TsValue DeleteTemplateProperty(TsArray array, string key)
    {
        if (HasTemplateProperty(array, key)) array.CheckTemplateWrite();
        return new TsBoolValue(true);
    }
}
