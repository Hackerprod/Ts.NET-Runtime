using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

// Native implementations of the JS-style globals the binder exposes
// (Math.*, Number.*, console.*) and of array/string instance members.
// Instance members receive the receiver as args[0].
public static class Builtins
{
    public static TsThrownException ScriptRangeError(string message) => ArrayScriptError("RangeError", message);

    internal static TsThrownException ArrayScriptError(string name, string message)
    {
        var error = new TsObject(name);
        error.SetField("name", TsValue.FromString(name));
        error.SetField("message", TsValue.FromString(message));
        return new TsThrownException(TsValue.FromObject(error));
    }

    private static readonly Dictionary<string, (int Consumes, Func<TsValue[], TsValue> Kernel)> MathTable = BuildMath();
    private static readonly Dictionary<string, Func<TsValue[], TsValue>> Table = Build();
    private const int JsonCompositeDepthLimit = 1000;
    internal const string JsonDepthExceededMessage = "Maximum JSON serialization depth exceeded";
    private static readonly JsonSerializerOptions LegacyJsonDepthOptions = new()
    {
        MaxDepth = JsonCompositeDepthLimit + 1,
        Converters = { new NativeDateJsonConverter() },
    };

    internal static TsThrownException TdzError(string name) =>
        ArrayScriptError("ReferenceError", $"Cannot access '{name}' before initialization");

    public static IReadOnlyCollection<string> Names => Table.Keys;

    public static bool TryGet(string name, out Func<TsValue[], TsValue> builtin) =>
        Table.TryGetValue(name, out builtin!);

    // The public table and contextual invocation use these same arithmetic delegates.
    // A negative count means every supplied argument, never an ignored extra.
    private static Dictionary<string, (int Consumes, Func<TsValue[], TsValue> Kernel)> BuildMath() =>
        new(StringComparer.Ordinal)
        {
            ["Math::abs"] = (1, args => Num(Math.Abs(MathArgument(args)))),
            ["Math::floor"] = (1, args => Num(Math.Floor(MathArgument(args)))),
            ["Math::ceil"] = (1, args => Num(Math.Ceiling(MathArgument(args)))),
            ["Math::round"] = (1, args => Num(RoundJsNumber(MathArgument(args)))),
            ["Math::trunc"] = (1, args => Num(Math.Truncate(MathArgument(args)))),
            ["Math::sqrt"] = (1, args => Num(Math.Sqrt(MathArgument(args)))),
            ["Math::cbrt"] = (1, args => Num(Math.Cbrt(MathArgument(args)))),
            ["Math::pow"] = (2, args =>
            {
                var @base = MathArgument(args);
                var exponent = MathArgument(args, 1);
                // ECMAScript differs from Math.Pow for these five input combinations.
                if ((@base == 1.0 && double.IsNaN(exponent)) ||
                    ((@base == 1.0 || @base == -1.0) && double.IsInfinity(exponent)))
                    return Num(double.NaN);

                return Num(Math.Pow(@base, exponent));
            }),
            ["Math::log"] = (1, args => Num(Math.Log(MathArgument(args)))),
            ["Math::log2"] = (1, args => Num(Math.Log2(MathArgument(args)))),
            ["Math::log10"] = (1, args => Num(Math.Log10(MathArgument(args)))),
            ["Math::exp"] = (1, args => Num(Math.Exp(MathArgument(args)))),
            ["Math::sign"] = (1, args =>
            {
                var n = MathArgument(args);
                return Num(double.IsNaN(n) || n == 0.0 ? n : n < 0.0 ? -1.0 : 1.0);
            }),
            ["Math::sin"] = (1, args =>
            {
                var n = MathArgument(args);
                return Num(n == 0.0 ? n : System.Math.Sin(n));
            }),
            ["Math::cos"] = (1, args => Num(System.Math.Cos(MathArgument(args)))),
            ["Math::fround"] = (1, args => Num((double)(float)MathArgument(args))),
            ["Math::clz32"] = (1, args => Num(CountLeadingZeroBits32(MathArgument(args)))),
            ["Math::imul"] = (2, args =>
            {
                double left = MathArgument(args);
                double right = MathArgument(args, 1);
                return Num(unchecked((int)(ToUInt32(left) * ToUInt32(right))));
            }),
            ["Math::acos"] = (1, args => Num(System.Math.Acos(MathArgument(args)))),
            ["Math::acosh"] = (1, args => Num(System.Math.Acosh(MathArgument(args)))),
            ["Math::asin"] = (1, args =>
            {
                var n = MathArgument(args);
                return Num(n == 0.0 ? n : System.Math.Asin(n));
            }),
            ["Math::asinh"] = (1, args =>
            {
                var n = MathArgument(args);
                return Num(n == 0.0 ? n : System.Math.Asinh(n));
            }),
            ["Math::cosh"] = (1, args => Num(System.Math.Cosh(MathArgument(args)))),
            ["Math::sinh"] = (1, args =>
            {
                var n = MathArgument(args);
                return Num(n == 0.0 ? n : System.Math.Sinh(n));
            }),
            ["Math::tan"] = (1, args =>
            {
                var n = MathArgument(args);
                return Num(n == 0.0 ? n : System.Math.Tan(n));
            }),
            ["Math::atan"] = (1, args =>
            {
                var n = MathArgument(args);
                return Num(n == 0.0 ? n : System.Math.Atan(n));
            }),
            ["Math::atan2"] = (2, args =>
            {
                double y = MathArgument(args);
                double x = MathArgument(args, 1);
                if (double.IsNaN(y) || double.IsNaN(x)) return Num(double.NaN);
                if (double.IsInfinity(y))
                {
                    double angle = double.IsPositiveInfinity(x) ? System.Math.PI / 4.0
                        : double.IsNegativeInfinity(x) ? 3.0 * System.Math.PI / 4.0
                        : System.Math.PI / 2.0;
                    return Num(System.Math.CopySign(angle, y));
                }
                if (y == 0.0)
                    return Num(BitConverter.DoubleToInt64Bits(x) < 0 ? System.Math.CopySign(System.Math.PI, y) : y);
                if (double.IsPositiveInfinity(x)) return Num(System.Math.CopySign(0.0, y));
                if (double.IsNegativeInfinity(x)) return Num(System.Math.CopySign(System.Math.PI, y));
                if (x == 0.0) return Num(System.Math.CopySign(System.Math.PI / 2.0, y));
                return Num(System.Math.Atan2(y, x));
            }),
            ["Math::atanh"] = (1, args =>
            {
                var n = MathArgument(args);
                return Num(n == 0.0 ? n : System.Math.Atanh(n));
            }),
            ["Math::tanh"] = (1, args =>
            {
                var n = MathArgument(args);
                return Num(n == 0.0 ? n : System.Math.Tanh(n));
            }),
            ["Math::random"] = (0, _ => Num(Random.Shared.NextDouble())),
            ["Math::min"] = (-1, Min),
            ["Math::max"] = (-1, Max),
            ["Math::hypot"] = (-1, Hypot),
        };

    internal static bool TryGetMathConsumption(string name, out int consumes)
    {
        if (MathTable.TryGetValue(name, out var policy))
        {
            consumes = policy.Consumes;
            return true;
        }
        consumes = 0;
        return false;
    }

    internal static double ConvertMathPrimitive(TsValue value) => MathNumber(value);

    private static Dictionary<string, Func<TsValue[], TsValue>> Build()
    {
        var rest = new Dictionary<string, Func<TsValue[], TsValue>>(StringComparer.Ordinal)
        {
            // ── Number ──
            ["Number::isInteger"] = args => Bool(NumberSlot(args) switch
            {
                TsInt32Value or TsInt64Value => true,
                TsFloat32Value f => float.IsFinite(f.Value) && f.Value == MathF.Truncate(f.Value),
                TsFloat64Value d => double.IsFinite(d.Value) && d.Value == Math.Truncate(d.Value),
                _ => false
            }),
            ["Number::isFinite"] = args => Bool(NumberSlot(args) switch
            {
                TsInt32Value or TsInt64Value or TsDecimalValue => true,
                TsFloat64Value d => double.IsFinite(d.Value),
                TsFloat32Value f => float.IsFinite(f.Value),
                _ => false
            }),
            ["Number::isNaN"] = args => Bool(NumberSlot(args) switch
            {
                TsFloat64Value d => double.IsNaN(d.Value),
                TsFloat32Value f => float.IsNaN(f.Value),
                _ => false
            }),
            ["Number::isSafeInteger"] = args =>
            {
                static bool IsSafeBinary64(double value) =>
                    value >= -9007199254740991d && value <= 9007199254740991d && value == Math.Truncate(value);

                return Bool(NumberSlot(args) switch
                {
                    TsInt32Value => true,
                    TsInt64Value l => l.Value >= -9007199254740991L && l.Value <= 9007199254740991L,
                    TsFloat32Value f => IsSafeBinary64((double)f.Value),
                    TsFloat64Value d => IsSafeBinary64(d.Value),
                    TsDecimalValue m => m.Value >= -9007199254740991m && m.Value <= 9007199254740991m
                        && m.Value == decimal.Truncate(m.Value),
                    _ => false
                });
            },
            ["Number::parseFloat"] = args => Num(ParseFloatPrefix(NumberPrimitiveText(NumberSlot(args)))),
            ["Number::parseInt"] = NumberParseInt,
            ["Number"] = args => Num(args.Length == 0 ? 0d : NumberPrimitiveValue(NumberSlot(args))),

            // ── console ──
            ["console::log"] = args => { Console.WriteLine(string.Join(" ", args.Select(FormatConsoleArgument))); return TsValue.Void; },
            ["console::error"] = args => { Console.Error.WriteLine(string.Join(" ", args.Select(FormatConsoleArgument))); return TsValue.Void; },
            ["console::warn"] = args => { Console.Error.WriteLine(string.Join(" ", args.Select(FormatConsoleArgument))); return TsValue.Void; },

            ["JSON::stringify"] = args => args.Length == 0 || args[0] is TsVoid or TsFunctionValue { IsMethodValue: true }
                ? TsValue.Void
                : TsValue.FromString(JsonStringify(args[0])),
            [NativeJsonParse.Name] = NativeJsonParse.Standalone,
            [ErrorMembers.InitName] = ErrorMembers.InitBuiltin,
            [NativeObjectKeys.Name] = NativeObjectKeys.Standalone,
            [NativeObjectKeys.ValuesName] = NativeObjectKeys.StandaloneFor("values"),
            [NativeObjectKeys.EntriesName] = NativeObjectKeys.StandaloneFor("entries"),
            [NativeObjectKeys.AssignName] = NativeObjectKeys.StandaloneFor("assign"),
            [NativeObjectKeys.HasOwnName] = NativeObjectKeys.StandaloneFor("hasOwn"),
            [NativeObjectKeys.FromEntriesName] = NativeObjectKeys.StandaloneFor("fromEntries"),

            // ── Array construction + statics ──
            ["Array::ctor"] = args =>
            {
                // new Array(n) → n empty slots; new Array(a, b, …) → elements.
                if (args.Length == 1 && args[0] is TsInt32Value or TsInt64Value or TsFloat64Value)
                {
                    int size = args[0] switch
                    {
                        TsInt32Value i when i.Value >= 0 && i.Value <= Array.MaxLength => i.Value,
                        TsInt64Value i when i.Value >= 0 && i.Value <= Array.MaxLength => checked((int)i.Value),
                        TsFloat64Value f when double.IsFinite(f.Value) && f.Value >= 0
                            && f.Value <= Array.MaxLength && Math.Truncate(f.Value) == f.Value => checked((int)f.Value),
                        _ => throw ArrayScriptError("RangeError", "Invalid array length")
                    };
                    var sized = new TsArray(Math.Max(size, 4));
                    for (int i = 0; i < size; i++)
                    {
                        ExecutionContext.Poll(i);
                        sized.SetHole(i);
                    }
                    return new TsArrayValue(sized);
                }
                var fromElements = new TsArray(args.Length);
                foreach (var arg in args) fromElements.Add(arg);
                return new TsArrayValue(fromElements);
            },
            ["Array::of"] = args =>
            {
                var arr = new TsArray(args.Length);
                foreach (var arg in args) arr.Add(arg);
                return new TsArrayValue(arr);
            },
            ["Array::isArray"] = args => Bool(args.Length > 0 && args[0] is TsArrayValue),
            ["Uint8Array::slice"] = args => Uint8ArrayOperations.Range(Bytes(args[0]), args, view: false),
            ["Uint8Array::subarray"] = args => Uint8ArrayOperations.Range(Bytes(args[0]), args, view: true),
            ["Uint8Array::reverse"] = args =>
            {
                var bytes = Bytes(args[0]);
                bytes.Reverse();
                return bytes;
            },
            ["Uint8Array::toReversed"] = args =>
            {
                var copy = new TsUint8ArrayValue(Bytes(args[0]).CopyBytes());
                copy.Reverse();
                return copy;
            },
            ["Uint8Array::set"] = args => Uint8ArrayOperations.Set(Bytes(args[0]), args),
            ["Uint8Array::at"] = args => Uint8ArrayOperations.At(Bytes(args[0]), args[1]),
            ["Uint8Array::includes"] = args => Bool(Uint8ArrayOperations.Search(Bytes(args[0]), args, reverse: false) >= 0),
            ["Uint8Array::indexOf"] = args => TsValue.FromInt32(Uint8ArrayOperations.Search(Bytes(args[0]), args, reverse: false)),
            ["Uint8Array::lastIndexOf"] = args => TsValue.FromInt32(Uint8ArrayOperations.Search(Bytes(args[0]), args, reverse: true)),
            ["Uint8Array::fill"] = args => Uint8ArrayOperations.Fill(Bytes(args[0]), args),
            ["Uint8Array::copyWithin"] = args => Uint8ArrayOperations.CopyWithin(Bytes(args[0]), args),
            ["Uint8Array::with"] = args => Uint8ArrayOperations.With(Bytes(args[0]), args),

            // ── Map instance members (receiver = args[0]) ──
            ["Map::set"] = args =>
            {
                var receiver = NativeMap.RequireReceiver(args);
                receiver.Value.Set(NativeMap.ArgOrVoid(args, 1), NativeMap.ArgOrVoid(args, 2));
                return receiver;
            },
            ["Map::get"] = args =>
                NativeMap.RequireReceiver(args).Value.Get(NativeMap.ArgOrVoid(args, 1)),
            ["Map::has"] = args =>
                Bool(NativeMap.RequireReceiver(args).Value.Contains(NativeMap.ArgOrVoid(args, 1))),
            ["Map::delete"] = args =>
                Bool(NativeMap.RequireReceiver(args).Value.Remove(NativeMap.ArgOrVoid(args, 1))),
            ["Map::clear"] = args =>
            {
                NativeMap.RequireReceiver(args).Value.Clear();
                return TsValue.Void;
            },
            ["Map::values"] = args =>
            {
                var receiver = NativeMap.RequireReceiver(args);
                var result = new TsArray();
                foreach (var entry in receiver.Value.Entries)
                    result.Add(entry.Value);
                return new TsArrayValue(result);
            },
            ["Map::keys"] = args =>
            {
                var receiver = NativeMap.RequireReceiver(args);
                var result = new TsArray();
                foreach (var entry in receiver.Value.Entries)
                    result.Add(entry.Key);
                return new TsArrayValue(result);
            },
            ["Map::entries"] = args =>
            {
                var receiver = NativeMap.RequireReceiver(args);
                var result = new TsArray();
                foreach (var entry in receiver.Value.Entries)
                    result.Add(CreateEntryPair(entry.Key, entry.Value));
                return new TsArrayValue(result);
            },

            // Date keeps the historical receiver-prefixed builtin ABI. These
            // same descriptors also back the VM's unbound property reads.
            [NativeDate.GetTimeMethod.QualifiedName] = args => NativeDate.GetTimeMethod.Invoke(args[0]),
            [NativeDate.ValueOfMethod.QualifiedName] = args => NativeDate.ValueOfMethod.Invoke(args[0]),
            [NativeDate.ToIsoStringMethod.QualifiedName] = args => NativeDate.ToIsoStringMethod.Invoke(args[0]),
            [NativeDate.GetUtcYearMethod.QualifiedName] = args => NativeDate.GetUtcYearMethod.Invoke(args[0]),
            [NativeDate.GetUtcMonthMethod.QualifiedName] = args => NativeDate.GetUtcMonthMethod.Invoke(args[0]),
            [NativeDate.GetUtcDateMethod.QualifiedName] = args => NativeDate.GetUtcDateMethod.Invoke(args[0]),
            [NativeDate.GetUtcDayMethod.QualifiedName] = args => NativeDate.GetUtcDayMethod.Invoke(args[0]),
            [NativeDate.GetUtcHoursMethod.QualifiedName] = args => NativeDate.GetUtcHoursMethod.Invoke(args[0]),
            [NativeDate.GetUtcMinutesMethod.QualifiedName] = args => NativeDate.GetUtcMinutesMethod.Invoke(args[0]),
            [NativeDate.GetUtcSecondsMethod.QualifiedName] = args => NativeDate.GetUtcSecondsMethod.Invoke(args[0]),
            [NativeDate.GetUtcMillisecondsMethod.QualifiedName] = args => NativeDate.GetUtcMillisecondsMethod.Invoke(args[0]),

            // Set instance members use the historical receiver-prefixed Call ABI.
            ["Set::add"] = args =>
            {
                var receiver = NativeSet.RequireReceiver(args);
                receiver.Value.Add(NativeSet.ArgOrVoid(args, 1));
                return receiver;
            },
            ["Set::has"] = args =>
                Bool(NativeSet.RequireReceiver(args).Value.Contains(NativeSet.ArgOrVoid(args, 1))),
            ["Set::delete"] = args =>
                Bool(NativeSet.RequireReceiver(args).Value.Remove(NativeSet.ArgOrVoid(args, 1))),
            ["Set::clear"] = args =>
            {
                NativeSet.RequireReceiver(args).Value.Clear();
                return TsValue.Void;
            },
            ["Set::values"] = SnapshotSetValues,
            ["Set::keys"] = SnapshotSetValues,
            ["Set::entries"] = args =>
            {
                var receiver = NativeSet.RequireReceiver(args);
                var result = new TsArray();
                foreach (var value in receiver.Value.Entries)
                    result.Add(CreateEntryPair(value, value));
                return new TsArrayValue(result);
            },

            // ── Global functions ──
            ["parseInt"] = ParseIntBuiltin,
            ["parseFloat"] = args => Num(ParseFloatPrefix(GlobalParseFloatText(NumberSlot(args)))),
            ["isNaN"] = args => Bool(double.IsNaN(MathNumber(NumberSlot(args)))),
            ["isFinite"] = args => Bool(double.IsFinite(MathNumber(NumberSlot(args)))),
            [NativeUri.EncodeComponent] = args => NativeUri.Invoke(NativeUri.EncodeComponent, args, null),
            [NativeUri.DecodeComponent] = args => NativeUri.Invoke(NativeUri.DecodeComponent, args, null),
            [NativeUri.Encode] = args => NativeUri.Invoke(NativeUri.Encode, args, null),
            [NativeUri.Decode] = args => NativeUri.Invoke(NativeUri.Decode, args, null),
            ["String"] = NativeString.ConvertValue,
            ["Boolean"] = args => Bool(args.Length > 0 && Interpreter.AsBool(args[0])),
            ["BigInt"] = args => ToBigInt(args.Length == 0 ? TsValue.Void : args[0]),
            [NativeRegex.TestName] = args => NativeRegex.TestBuiltin(args),
            ["Generator::next"] = args =>
            {
                if (args.Length < 1 || args[0] is not TsGeneratorValue generator)
                    throw new InvalidOperationException("Generator.next requires a generator receiver");
                if (!generator.TryNextLegacy(out var value, out var done))
                    throw new InvalidOperationException("Generator.next must be executed by the interpreter");
                var result = new TsObject("Object");
                result.SetField("value", value);
                result.SetField("done", Bool(done));
                return new TsObjectValue(result);
            },

            // ── Array instance members (receiver = args[0]) ──
            ["Array::push"] = args =>
            {
                var arr = Arr(args[0]);
                arr.CheckTemplateWrite();
                for (int i = 1; i < args.Length; i++) arr.Add(args[i]);
                return TsValue.FromInt32(arr.Count);
            },
            ["Array::pop"] = args =>
            {
                var arr = Arr(args[0]);
                if (arr.Count == 0) return TsValue.Void;
                var last = arr.Get(arr.Count - 1);
                arr.RemoveLast();
                return last;
            },
            ["Array::shift"] = args =>
            {
                var arr = Arr(args[0]);
                if (arr.Count == 0) return TsValue.Void;
                var first = arr.Get(0);
                arr.RemoveAt(0);
                return first;
            },
            ["Array::unshift"] = args =>
            {
                var arr = Arr(args[0]);
                arr.CheckTemplateWrite();
                for (int i = args.Length - 1; i >= 1; i--) arr.Insert(0, args[i]);
                return TsValue.FromInt32(arr.Count);
            },
            ["Array::splice"] = args =>
            {
                var arr = Arr(args[0]);
                int length = arr.Count;
                int start = 0;
                if (args.Length > 1)
                {
                    start = ArrayIPosition(args[1], length);
                }

                int remaining = length - start;
                int deleteCount = args.Length > 1 ? remaining : 0;
                if (args.Length > 2)
                {
                    deleteCount = TryArrayPrimitiveInteger(args[2], out double count)
                        ? (int)Math.Clamp(count, 0, remaining)
                        : Math.Clamp(I(args[2]), 0, remaining);
                }

                arr.CheckTemplateWrite();
                var removed = new TsArray(deleteCount);
                for (int i = 0; i < deleteCount; i++)
                {
                    if (arr.IsHole(start))
                        removed.SetHole(i);
                    else
                        removed.Add(arr.Get(start));
                    arr.RemoveAt(start);
                }

                for (int i = args.Length - 1; i >= 3; i--)
                    arr.Insert(start, args[i]);

                return new TsArrayValue(removed);
            },
            ["Array::reverse"] = args => { Arr(args[0]).Reverse(); return args[0]; },
            ["Array::toReversed"] = args =>
            {
                var source = Arr(args[0]);
                int count = source.Count;
                var copy = new TsArray(count);
                for (int i = count - 1; i >= 0; i--)
                {
                    ExecutionContext.Poll(count - 1 - i);
                    copy.Add(source.Get(i));
                }
                return new TsArrayValue(copy);
            },
            ["Array::includes"] = args =>
            {
                var arr = Arr(args[0]);
                int length = arr.Count;
                if (length == 0) return Bool(false);

                int start = args.Length > 2 ? FillIndex(args[2], length) : 0;
                return Bool(IndexOf(arr, args.Length > 1 ? args[1] : TsValue.Void, sameValueZero: true, start: start) >= 0);
            },
            ["Array::indexOf"] = args =>
            {
                var arr = Arr(args[0]);
                int length = arr.Count;
                if (length == 0) return TsValue.FromInt32(-1);

                int start = args.Length > 2 ? FillIndex(args[2], length) : 0;
                return TsValue.FromInt32(IndexOf(arr, args.Length > 1 ? args[1] : TsValue.Void, start: start));
            },
            ["Array::lastIndexOf"] = args =>
            {
                var arr = Arr(args[0]);
                int length = arr.Count;
                if (length == 0) return TsValue.FromInt32(-1);

                int start = length - 1;
                if (args.Length > 2)
                {
                    double index = ArrayDPosition(args[2]);
                    if (index < -length) return TsValue.FromInt32(-1);
                    start = index < 0 ? (int)(length + index) : (int)Math.Min(index, start);
                }

                for (int i = start; i >= 0; i--)
                {
                    ExecutionContext.Poll(start - i);
                    if (!arr.IsHole(i) && Interpreter.StrictEquals(arr.Get(i), args.Length > 1 ? args[1] : TsValue.Void)) return TsValue.FromInt32(i);
                }
                return TsValue.FromInt32(-1);
            },
            ["Array::join"] = args =>
            {
                var arr = Arr(args[0]);
                string sep = args.Length > 1 && args[1] is not TsVoid ? S(args[1]) : ",";
                AdmitByteArrayJoin(arr, sep);
                long units = 0;
                return TsValue.FromString(string.Join(sep, Enumerable.Range(0, arr.Count).Select(i =>
                {
                    ExecutionContext.Poll(i);
                    string piece = JoinElement(arr.Get(i));
                    units += piece.Length + (i == 0 ? 0 : sep.Length);
                    EngineCeilings.StringLength(units);
                    return piece;
                })));

                static string JoinElement(TsValue element)
                {
                    if (element is TsArrayValue nested && TryFormatNestedArrayJoin(nested.Value, out string inner))
                        return inner;
                    return element switch
                    {
                        TsNull or TsVoid => string.Empty,
                        TsBoolValue => S(element),
                        TsFloat32Value f32 => Uint8ArrayOperations.CanonicalFloatText(f32.Value),
                        TsFloat64Value f64 => Uint8ArrayOperations.CanonicalNumberText(f64.Value),
                        TsDecimalValue dec when dec.Value != 0m => dec.Value.ToString(CultureInfo.InvariantCulture),
                        _ => element.ToString() ?? string.Empty
                    };
                }
            },
            ["Array::slice"] = args =>
            {
                var arr = Arr(args[0]);
                int start = args.Length > 1 ? ArrayIPosition(args[1], arr.Count) : 0;
                int end = args.Length > 2 && args[2] is not TsVoid ? ArrayIPosition(args[2], arr.Count) : arr.Count;
                var result = new TsArray(Math.Max(end - start, 0));
                for (int i = start; i < end; i++)
                {
                    ExecutionContext.Poll(i - start);
                    if (arr.IsHole(i)) result.SetHole(i - start);
                    else result.Add(arr.Get(i));
                }
                return new TsArrayValue(result);
            },
            ["Array::flat"] = args =>
            {
                var array = Arr(args[0]);
                double depth = args.Length == 1 ? 1 : args[1] switch
                {
                    TsVoid => 1,
                    TsNull => 0,
                    TsBoolValue b => b.Value ? 1d : 0d,
                    TsInt32Value i => i.Value,
                    TsInt64Value l => l.Value,
                    TsUInt64Value u => u.Value,
                    TsFloat32Value f when float.IsNaN(f.Value) => 0,
                    TsFloat32Value f when float.IsFinite(f.Value) => Math.Truncate(f.Value),
                    TsFloat64Value d => ToArrayInteger(d.Value),
                    TsStringValue s => FlatStringDepth(s),
                    TsDecimalValue m => (double)decimal.Truncate(m.Value),
                    _ => throw new InvalidOperationException("Array.flat depth must be a finite number or undefined")
                };
                depth = Math.Max(0, depth);

                var result = new TsArray();
                // Only unbounded traversal needs a path set. The same backing may be visited again
                // once it has left the path, and each occurrence contributes its entries.
                HashSet<TsArray>? active = double.IsPositiveInfinity(depth)
                    ? new HashSet<TsArray>(ReferenceEqualityComparer.Instance) { array }
                    : null;
                var frames = new Stack<(TsArray Array, int Length, int NextIndex, long Level)>();
                frames.Push((array, array.Count, 0, 0));
                int visited = 0;
                while (frames.TryPop(out var frame))
                {
                    while (frame.NextIndex < frame.Length)
                    {
                        ExecutionContext.Poll(visited++);
                        int index = frame.NextIndex++;
                        if (frame.Array.IsHole(index)) continue;
                        var value = frame.Array.Get(index);
                        if (frame.Level < depth && value is TsArrayValue nested)
                        {
                            var child = nested.Value;
                            if (active is not null && !active.Add(child))
                                throw new InvalidOperationException("Array.flat cannot traverse a circular array at unbounded depth");
                            // Save the parent at its next index, then visit the child in order.
                            frames.Push(frame);
                            frame = (child, child.Count, 0, frame.Level + 1);
                        }
                        else
                            result.Add(value);
                    }
                    active?.Remove(frame.Array);
                }
                return new TsArrayValue(result);
            },
            ["Array::concat"] = args =>
            {
                var result = new TsArray();
                foreach (var arg in args)
                {
                    if (arg is TsArrayValue av)
                    {
                        for (int i = 0; i < av.Value.Count; i++)
                        {
                            ExecutionContext.Poll(i);
                            if (av.Value.IsHole(i)) result.SetHole(result.Count);
                            else result.Add(av.Value.Get(i));
                        }
                    }
                    else
                        result.Add(arg);
                }
                return new TsArrayValue(result);
            },
            ["Array::fill"] = args =>
            {
                var arr = Arr(args[0]);
                int length = arr.Count;
                int start = args.Length > 2 ? FillIndex(args[2], length) : 0;
                int end = args.Length > 3 && args[3] is not TsVoid ? FillIndex(args[3], length) : length;
                var value = args.Length > 1 ? args[1] : TsValue.Void;
                for (int i = start; i < end; i++) arr.Set(i, value);
                return args[0];
            },

            // ── String instance members (receiver = args[0]) ──
            [NativeString.ConstructBox] = NativeString.RejectUnscopedMemberReference,
            [NativeString.IsBox] = NativeString.RejectUnscopedMemberReference,
            [NativeString.InvokeMemberReference] = NativeString.RejectUnscopedMemberReference,
            [TypeSharp.IR.TdzOperand.Uninit] = args => TsVoid.Uninitialized(((TsStringValue)args[0]).Value),
            [TypeSharp.IR.TdzOperand.Check] = args => args[0] is TsVoid { TdzName: { } n }
                ? throw TdzError(n) : args[0],
            ["Error::toString"] = args => args.Length > 0 && args[0] is TsObjectValue errorSelf && ErrorMembers.IsErrorObject(errorSelf.Value)
                ? TsValue.FromString(ErrorMembers.Display(errorSelf.Value)) : throw ArrayScriptError("TypeError", "Error.prototype.toString requires that 'this' be an Error"),
            [TypeSharp.IR.StringValueOperand.IsWellFormed] = args => NativeString.WellFormed(args, repair: false),
            [TypeSharp.IR.StringValueOperand.ToWellFormed] = args => NativeString.WellFormed(args, repair: true),
            ["String::charAt"] = NativeString.CharAt,
            ["String::charCodeAt"] = NativeString.CharCodeAt,
            ["String::codePointAt"] = NativeString.CodePointAt,
            ["String::at"] = NativeString.At,
            ["String::toUpperCase"] = args => TsValue.FromString(StringUppercaseExpansions.Uppercase(NativeString.Receiver(args))),
            ["String::toLowerCase"] = args => TsValue.FromString(Lowercase(NativeString.Receiver(args))),
            ["String::trim"] = args => TsValue.FromString(TrimEcmaWhitespace(NativeString.Receiver(args))),
            ["String::trimStart"] = args => TsValue.FromString(TrimStartEcmaWhitespace(NativeString.Receiver(args))),
            ["String::trimEnd"] = args => TsValue.FromString(TrimEndEcmaWhitespace(NativeString.Receiver(args))),
            ["String::substring"] = NativeString.Substring,
            ["String::slice"] = NativeString.Slice,
            ["String::repeat"] = NativeString.Repeat,
            ["String::concat"] = NativeString.Concat,
            ["String::includes"] = args => NativeString.Search(args, NativeString.SearchKind.Includes),
            ["String::startsWith"] = args => NativeString.Search(args, NativeString.SearchKind.Starts),
            ["String::endsWith"] = args => NativeString.Search(args, NativeString.SearchKind.Ends),
            ["String::indexOf"] = args => NativeString.Search(args, NativeString.SearchKind.IndexOf),
            ["String::lastIndexOf"] = args => NativeString.Search(args, NativeString.SearchKind.LastIndexOf),
            ["String::replace"] = args => NativeString.Replace(args, all: false),
            ["String::replaceAll"] = args => NativeString.Replace(args, all: true),
            ["String::padStart"] = args => NativeString.Pad(args, before: true),
            ["String::padEnd"] = args => NativeString.Pad(args, before: false),
            ["String::split"] = NativeString.Split,
        };
        var t = new Dictionary<string, Func<TsValue[], TsValue>>(StringComparer.Ordinal);
        foreach (var (name, policy) in MathTable) t.Add(name, policy.Kernel);
        foreach (var (name, kernel) in rest) t.Add(name, kernel);
        foreach (var member in NativeUrlSearchParams.Members)
        {
            string qualified = NativeUrlSearchParams.Prefix + member;
            t.Add(qualified, args => NativeUrlSearchParams.Invoke(qualified, args, null));
        }
        return t;
    }

    private static int CountLeadingZeroBits32(double value) =>
        System.Numerics.BitOperations.LeadingZeroCount(ToUInt32(value));

    private static uint ToUInt32(double value)
    {
        if (!double.IsFinite(value) || value == 0d)
            return 0u;

        const double modulus = 4294967296d;
        double remainder = Math.Truncate(value) % modulus;
        if (remainder < 0d)
            remainder += modulus;
        return (uint)remainder;
    }

    private static double RoundJsNumber(double value)
    {
        if (!double.IsFinite(value) || value == 0.0)
            return value;

        double truncated = Math.Truncate(value);
        if (truncated == value)
            return value;

        // Compare the fraction directly, without rounding value + 0.5.
        double fraction = value - truncated;
        if (fraction >= 0.5)
            return truncated + 1.0;
        if (fraction < -0.5)
            return truncated - 1.0;

        return truncated == 0.0 ? Math.CopySign(0.0, value) : truncated;
    }

    // This policy is local to Math: fixed methods read their actual argument
    // slots in order, and an absent slot is the same as explicit undefined.
    private static double MathArgument(TsValue[] args, int index = 0) =>
        MathNumber(index < args.Length ? args[index] : TsValue.Void);

    private static double MathNumber(TsValue value) => value switch
    {
        TsNull => 0d,
        TsStringValue text => EcmaNumberText.Parse(text.Value),
        TsBigIntValue => throw MathBigIntTypeError(),
        TsInt32Value or TsInt64Value or TsUInt64Value or TsFloat32Value or
            TsFloat64Value or TsDecimalValue or TsBoolValue => D(value),
        _ => double.NaN
    };

    private static TsThrownException MathBigIntTypeError()
    {
        var error = new TsObject("TypeError");
        error.SetField("name", TsValue.FromString("TypeError"));
        error.SetField("message", TsValue.FromString("Cannot convert a BigInt value to a number"));
        return new TsThrownException(TsValue.FromObject(error));
    }

    private static TsValue Min(TsValue[] args) => Extremum(args, minimum: true);

    private static TsValue Max(TsValue[] args) => Extremum(args, minimum: false);

    private static TsValue Extremum(TsValue[] args, bool minimum)
    {
        double best = minimum ? double.PositiveInfinity : double.NegativeInfinity;
        bool hasNaN = false;
        foreach (var arg in args)
        {
            // A NaN determines the result but does not skip later coercion.
            double value = MathNumber(arg);
            if (double.IsNaN(value))
            {
                hasNaN = true;
                continue;
            }

            if (minimum ? value < best : value > best)
                best = value;
            else if (value == 0d && best == 0d && double.IsNegative(value) == minimum)
                best = value;
        }

        return Num(hasNaN ? double.NaN : best);
    }

    private static TsValue Hypot(TsValue[] args)
    {
        Span<double> magnitudes = args.Length <= 16
            ? stackalloc double[args.Length]
            : new double[args.Length];
        double max = 0d;
        bool hasInfinity = false;
        bool hasNaN = false;
        for (int i = 0; i < args.Length; i++)
        {
            double magnitude = Math.Abs(MathNumber(args[i]));
            magnitudes[i] = magnitude;
            if (double.IsInfinity(magnitude))
                hasInfinity = true;
            else if (double.IsNaN(magnitude))
                hasNaN = true;
            else if (magnitude > max)
                max = magnitude;
        }

        if (hasInfinity) return Num(double.PositiveInfinity);
        if (hasNaN) return Num(double.NaN);
        if (max == 0d) return Num(0d);

        double sum = 0d;
        double compensation = 0d;
        foreach (double magnitude in magnitudes)
        {
            // Direct division also works when the scale is subnormal.
            double scaled = magnitude / max;
            double term = scaled * scaled - compensation;
            double next = sum + term;
            compensation = (next - sum) - term;
            sum = next;
        }

        return Num(max * Math.Sqrt(sum));
    }

    private static double D(TsValue v) => v switch
    {
        TsInt32Value i => i.Value,
        TsInt64Value l => l.Value,
        TsUInt64Value u => u.Value,
        TsBigIntValue b => (double)b.Value,
        TsFloat32Value f => f.Value,
        TsFloat64Value d => d.Value,
        TsDecimalValue m => (double)m.Value,
        TsBoolValue b => b.Value ? 1 : 0,
        TsStringValue s when double.TryParse(
            s.Value.Trim(),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var parsed) => parsed,
        _ => double.NaN
    };

    // RT-85: each byte array in a join becomes up to four characters a byte, as often as it is repeated.
    private static void AdmitByteArrayJoin(TsArray array, string separator)
    {
        long units = 0;
        bool bytes = false;
        for (int i = 0; i < array.Count; i++)
        {
            ExecutionContext.Poll(i);
            switch (array.Get(i))
            {
                case TsUint8ArrayValue element:
                    bytes = true;
                    units += element.TextLength;
                    ExecutionContext.AdmitText(units); // stop measuring once it cannot fit
                    break;
                case TsStringValue element:
                    units += element.Value.Length;
                    break;
            }
        }
        if (bytes) ExecutionContext.AdmitText(units + (long)separator.Length * (array.Count - 1));
    }

    private static bool TryFormatNestedArrayJoin(TsArray array, out string result)
    {
        var text = new StringBuilder();
        var active = new HashSet<TsArray>(ReferenceEqualityComparer.Instance) { array };
        var frames = new Stack<(TsArray Array, int Length, int NextIndex)>();
        frames.Push((array, array.Count, 0));
        int visited = 0;
        while (frames.TryPop(out var frame))
        {
            while (frame.NextIndex < frame.Length)
            {
                ExecutionContext.Poll(visited++);
                int index = frame.NextIndex++;
                if (index != 0) EngineCeilings.Append(text, ",");
                switch (frame.Array.Get(index))
                {
                    case TsArrayValue nested when active.Add(nested.Value):
                        frames.Push(frame);
                        frame = (nested.Value, nested.Value.Count, 0);
                        break;
                    case TsInt32Value n: EngineCeilings.Append(text, n.Value.ToString(CultureInfo.InvariantCulture)); break;
                    case TsFloat64Value n when double.IsFinite(n.Value):
                        EngineCeilings.Append(text, Uint8ArrayOperations.CanonicalNumberText(n.Value));
                        break;
                    case TsStringValue field: EngineCeilings.Append(text, field.Value); break;
                    case TsBoolValue flag: EngineCeilings.Append(text, flag.Value ? "true" : "false"); break;
                    case TsNull or TsVoid: break;
                    default:
                        // Neither a partial field nor an ineligible child escapes to the outer join.
                        result = string.Empty;
                        return false;
                }
            }
            active.Remove(frame.Array);
        }
        result = text.ToString();
        return true;
    }

    private static double FlatStringDepth(TsStringValue value)
    {
        string text = TrimEcmaWhitespace(value.Value);
        double depth = EcmaNumberText.Parse(text);
        if (text is "Infinity" or "+Infinity" or "-Infinity") return depth;
        // Overflow is not an explicit Infinity argument. Keep the historical rejection
        // of noncanonical CLR nonfinite text even where the ECMAScript grammar rejects it.
        if (double.IsInfinity(depth) || double.IsInfinity(D(value)))
            throw new InvalidOperationException("Array.flat depth must be a finite number or undefined");
        return ToArrayInteger(depth);
    }

    private static int I(TsValue v) => TypeSharp.Syntax.NumericConversion.SaturatingToInt32(D(v));

    internal static TsValue ToBigInt(TsValue value) => value switch
    {
        TsBigIntValue => value,
        TsInt32Value i => TsValue.FromBigInt(new BigInteger(i.Value)),
        TsInt64Value l => TsValue.FromBigInt(new BigInteger(l.Value)),
        TsUInt64Value u => TsValue.FromBigInt(new BigInteger(u.Value)),
        TsFloat32Value f => IntegralFloatToBigInt(f.Value),
        TsFloat64Value d => IntegralFloatToBigInt(d.Value),
        TsDecimalValue m => m.Value == decimal.Truncate(m.Value)
            ? TsValue.FromBigInt(new BigInteger(m.Value))
            : throw BigIntError("RangeError", "Cannot convert a non-integer number to BigInt"),
        TsStringValue s => TsValue.FromBigInt(ParseBigIntText(s.Value)),
        TsBoolValue b => TsValue.FromBigInt(b.Value ? BigInteger.One : BigInteger.Zero),
        _ => throw BigIntError("TypeError", "Cannot convert value to BigInt")
    };

    // Single widens to Double exactly. Decimal must stay on its separate exact path.
    private static TsValue IntegralFloatToBigInt(double value) =>
        double.IsFinite(value) && value == Math.Truncate(value)
            ? TsValue.FromBigInt(new BigInteger(value))
            : throw BigIntError("RangeError", "Cannot convert a non-integer number to BigInt");

    private static BigInteger ParseBigIntText(string text)
    {
        var token = TrimEcmaWhitespace(text).AsSpan();
        if (token.IsEmpty)
            return BigInteger.Zero;

        bool hasSign = token[0] is '+' or '-';
        bool negative = token[0] == '-';
        int radix = 10;
        if (!hasSign && token.Length >= 2 && token[0] == '0')
        {
            radix = token[1] switch
            {
                'x' or 'X' => 16,
                'o' or 'O' => 8,
                'b' or 'B' => 2,
                _ => 10
            };
        }

        var digits = token[(hasSign ? 1 : radix == 10 ? 0 : 2)..];
        if (digits.IsEmpty)
            throw BigIntError("SyntaxError", "Cannot convert string to BigInt");

        // Validate the complete ASCII token before parsing; CLR parsing alone
        // does not enforce the ECMAScript digit and trailing-NUL rules.
        if (radix == 10)
        {
            foreach (char ch in digits)
            {
                if (ch is < '0' or > '9')
                    throw BigIntError("SyntaxError", "Cannot convert string to BigInt");
            }

            var magnitude = BigInteger.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
            return negative ? -magnitude : magnitude;
        }

        // Nondecimal forms are unsigned magnitudes, including 0xFF.
        var result = BigInteger.Zero;
        foreach (char ch in digits)
        {
            int digit = ch switch
            {
                >= '0' and <= '9' => ch - '0',
                >= 'a' and <= 'f' => ch - 'a' + 10,
                >= 'A' and <= 'F' => ch - 'A' + 10,
                _ => -1
            };
            if (digit < 0 || digit >= radix)
                throw BigIntError("SyntaxError", "Cannot convert string to BigInt");
            result = result * radix + digit;
        }
        return result;
    }

    internal static TsThrownException BigIntError(string name, string message)
    {
        var error = new TsObject(name);
        error.SetField("name", TsValue.FromString(name));
        error.SetField("message", TsValue.FromString(message));
        return new TsThrownException(TsValue.FromObject(error));
    }

    // ECMAScript WhiteSpace and LineTerminator; NEL is not included.
    internal static bool IsEcmaTrimWhitespace(char ch) =>
        ch is '\t' or '\v' or '\f' or '\uFEFF' or '\r' or '\n' or '\u2028' or '\u2029' ||
        char.GetUnicodeCategory(ch) == UnicodeCategory.SpaceSeparator;

    private static string Lowercase(string text)
    {
        const char capitalSigma = '\u03A3';
        char[]? rewritten = null;
        for (int i = text.IndexOf(capitalSigma); i >= 0 && i < text.Length;
             i = text.IndexOf(capitalSigma, i + 1))
        {
            if (!StringFinalSigma.IsFinal(text, i))
                continue;

            // Both scans use the original text, including adjacent capital sigmas.
            rewritten ??= text.ToCharArray();
            rewritten[i] = '\u03C2';
        }

        if (rewritten is not null) text = new string(rewritten);
        return text.Replace("\u0130", "\u0069\u0307", StringComparison.Ordinal).ToLowerInvariant();
    }

    private static string TrimEcmaWhitespace(string text)
    {
        int start = 0;
        int end = text.Length;
        while (start < end && IsEcmaTrimWhitespace(text[start]))
            start++;
        while (end > start && IsEcmaTrimWhitespace(text[end - 1]))
            end--;
        return start == 0 && end == text.Length ? text : text[start..end];
    }

    private static string TrimStartEcmaWhitespace(string text)
    {
        int start = 0;
        while (start < text.Length && IsEcmaTrimWhitespace(text[start]))
            start++;
        return start == 0 ? text : text[start..];
    }

    private static string TrimEndEcmaWhitespace(string text)
    {
        int end = text.Length;
        while (end > 0 && IsEcmaTrimWhitespace(text[end - 1]))
            end--;
        return end == text.Length ? text : text[..end];
    }

    private static TsValue NumberSlot(TsValue[] args, int index = 0) =>
        index < args.Length ? args[index] : TsValue.Void;

    private static double NumberPrimitiveValue(TsValue value) => value switch
    {
        TsNull => 0d,
        TsStringValue text => EcmaNumberText.Parse(text.Value),
        TsBigIntValue big => EcmaNumberText.BoundedIntegerToDouble(big.Value),
        _ => D(value)
    };

    private static string NumberPrimitiveText(TsValue value) => value switch
    {
        TsFloat64Value number => Uint8ArrayOperations.CanonicalNumberText(number.Value),
        // A Float32 supplied by CLR is a Number with its exact widened value (RT-33 keeps this per-site choice).
        TsFloat32Value number => Uint8ArrayOperations.CanonicalNumberText(number.Value),
        TsInt32Value n => n.Value.ToString(CultureInfo.InvariantCulture),
        TsInt64Value n => n.Value.ToString(CultureInfo.InvariantCulture),
        TsUInt64Value n => n.Value.ToString(CultureInfo.InvariantCulture),
        TsDecimalValue n => n.Value.ToString(CultureInfo.InvariantCulture),
        TsBigIntValue n => n.Value.ToString(CultureInfo.InvariantCulture),
        TsStringValue text => text.Value,
        TsBoolValue boolean => boolean.Value ? "true" : "false",
        TsNull => "null",
        TsVoid => "undefined",
        // This is not an object/array ToPrimitive implementation.
        _ => S(value)
    };

    private static TsValue NumberParseInt(TsValue[] args)
    {
        string text = NumberPrimitiveText(NumberSlot(args));
        var radix = NumberSlot(args, 1);
        if (radix is TsBigIntValue)
            throw MathBigIntTypeError(); // Both native ToNumber sites reject the explicit BigInt carrier.
        int radix32 = unchecked((int)ToUInt32(NumberPrimitiveValue(radix)));
        return Num(ParseIntExplicitRadix(text, radix32));
    }

    internal static double ConvertNumberPrimitive(TsValue value) => NumberPrimitiveValue(value);
    internal static string FormatNumberPrimitiveText(TsValue value) => NumberPrimitiveText(value);
    internal static TsValue ParseNumberFloatText(string text) => Num(ParseFloatPrefix(text));
    internal static TsValue ParseNumberIntText(string text, TsValue radix)
    {
        if (radix is TsBigIntValue)
            throw MathBigIntTypeError();
        int radix32 = unchecked((int)ToUInt32(NumberPrimitiveValue(radix)));
        return Num(ParseIntExplicitRadix(text, radix32));
    }

    // Only floating carriers change their text representation here; preserve other legacy carriers.
    private static string GlobalParseFloatText(TsValue value) =>
        value is TsFloat32Value or TsFloat64Value ? NumberPrimitiveText(value) : S(value);

    private static bool IsDefaultGlobalParseIntRadix(TsValue radix) => radix switch
    {
        TsVoid or TsNull => true,
        TsBoolValue boolean => !boolean.Value,
        TsInt32Value number => number.Value == 0,
        TsFloat32Value number => number.Value == 0 || !float.IsFinite(number.Value),
        TsFloat64Value number => number.Value == 0 || !double.IsFinite(number.Value),
        TsDecimalValue number => number.Value == 0m,
        _ => false
    };

    private static TsValue ParseIntBuiltin(TsValue[] args)
    {
        if (args.Length == 0)
            return Num(double.NaN);

        TsValue first = NumberSlot(args);
        TsValue radixArg = NumberSlot(args, 1);
        if (first is TsStringValue primitiveString)
        {
            if (IsDefaultGlobalParseIntRadix(radixArg))
                return Num(ParseIntExplicitRadix(primitiveString.Value, 0));
            if (radixArg is TsBoolValue) // false took the default branch; true is radix 1.
                return Num(ParseIntExplicitRadix(primitiveString.Value, 1));
        }

        // Non-string first arguments and unrecognized radix carriers retain the global legacy path.
        string input = S(first);
        if (args.Length > 1 && TryGetExplicitParseIntRadix(radixArg, out int explicitRadix))
            return Num(ParseIntExplicitRadix(input, explicitRadix));

        string text = input.Trim();
        int radix = args.Length > 1 ? I(radixArg) : 10;
        try
        {
            return Num(Convert.ToInt64(text, radix));
        }
        catch
        {
            return Num(long.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var direct) ? direct : double.NaN);
        }
    }

    private static bool TryGetExplicitParseIntRadix(TsValue value, out int radix)
    {
        radix = 0;
        // Check decimal integrality before conversion could round a fraction to an integer.
        if (value is TsDecimalValue decimalValue)
        {
            decimal number = decimalValue.Value;
            if (number is < int.MinValue or > int.MaxValue or 0 || decimal.Truncate(number) != number)
                return false;
            radix = (int)number;
            return true;
        }

        if (value is not (TsInt32Value or TsFloat32Value or TsFloat64Value))
            return false;

        double numeric = D(value);
        if (!double.IsFinite(numeric) || numeric is < int.MinValue or > int.MaxValue or 0 ||
            Math.Truncate(numeric) != numeric)
            return false;
        radix = (int)numeric;
        return true;
    }

    private static double ParseIntExplicitRadix(ReadOnlySpan<char> text, int radix)
    {
        if (radix != 0 && (radix is < 2 or > 36))
            return double.NaN;

        int index = 0;
        while (index < text.Length && IsEcmaTrimWhitespace(text[index]))
            index++;
        bool negative = index < text.Length && text[index] == '-';
        if (index < text.Length && text[index] is '+' or '-')
            index++;
        if ((radix is 0 or 16) && text.Length - index >= 2 &&
            text[index] == '0' && text[index + 1] is 'x' or 'X')
        {
            radix = 16;
            index += 2;
        }
        if (radix == 0)
            radix = 10;

        int start = index;
        System.Numerics.BigInteger magnitude = System.Numerics.BigInteger.Zero;
        for (; index < text.Length; index++)
        {
            char ch = text[index];
            int digit = ch switch
            {
                >= '0' and <= '9' => ch - '0',
                >= 'A' and <= 'Z' => ch - 'A' + 10,
                >= 'a' and <= 'z' => ch - 'a' + 10,
                _ => radix
            };
            if (digit >= radix)
                break;
            magnitude = magnitude * radix + digit;
            // At 2^1024 or above, every extension of the valid prefix also overflows.
            if (magnitude.GetBitLength() > 1024)
                return negative ? double.NegativeInfinity : double.PositiveInfinity;
        }

        if (index == start)
            return double.NaN;
        // Parse the exact magnitude to get binary64 nearest-even rounding.
        double rounded = double.Parse(magnitude.ToString(CultureInfo.InvariantCulture),
            NumberStyles.None, CultureInfo.InvariantCulture);
        return negative ? -rounded : rounded;
    }

    private static double ParseFloatPrefix(ReadOnlySpan<char> text)
    {
        static bool IsDigit(char ch) => ch is >= '0' and <= '9';

        int index = 0;
        while (index < text.Length && IsEcmaTrimWhitespace(text[index]))
            index++;

        int start = index;
        bool negative = index < text.Length && text[index] == '-';
        if (index < text.Length && text[index] is '+' or '-')
            index++;

        if (text[index..].StartsWith("Infinity", StringComparison.Ordinal))
            return negative ? double.NegativeInfinity : double.PositiveInfinity;

        int integerStart = index;
        while (index < text.Length && IsDigit(text[index]))
            index++;
        bool hasDigits = index > integerStart;
        if (index < text.Length && text[index] == '.')
        {
            int fractionStart = ++index;
            while (index < text.Length && IsDigit(text[index]))
                index++;
            hasDigits |= index > fractionStart;
        }

        if (!hasDigits)
            return double.NaN;

        int end = index;
        if (index < text.Length && text[index] is 'e' or 'E')
        {
            index++;
            if (index < text.Length && text[index] is '+' or '-')
                index++;
            int exponentStart = index;
            while (index < text.Length && IsDigit(text[index]))
                index++;
            // An incomplete exponent leaves the mantissa as the longest valid prefix.
            if (index > exponentStart)
                end = index;
        }

        if (!double.TryParse(text[start..end], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return double.NaN;
        return negative && value == 0d ? Math.CopySign(0d, -1d) : value;
    }

    internal static string S(TsValue v) => v switch
    {
        TsStringValue s => s.Value,
        TsBoolValue b => b.Value ? "true" : "false",
        TsNull => "null",
        TsVoid => "undefined",
        TsBigIntValue b => b.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        TsFloat64Value or TsInt32Value or TsInt64Value or TsUInt64Value or TsDecimalValue => NumberPrimitiveText(v),
        _ => v.ToString() ?? ""
    };

    private static TsArray Arr(TsValue v) => v is TsArrayValue a
        ? a.Value
        : throw new InvalidOperationException($"Receiver is not an array, got {DescribeValue(v)}");

    private static TsUint8ArrayValue Bytes(TsValue v) => v is TsUint8ArrayValue b
        ? b
        : throw new InvalidOperationException("Receiver is not a Uint8Array");

    private static TsValue SnapshotSetValues(TsValue[] args)
    {
        var receiver = NativeSet.RequireReceiver(args);
        var result = new TsArray();
        foreach (var value in receiver.Value.Entries)
            result.Add(value);
        return new TsArrayValue(result);
    }

    internal static bool TryGetNativeDateTimestamp(TsObjectValue value, out double result) =>
        NativeDate.TryGetTimestamp(value, out result);

    private sealed record NativeDateJson(string Iso);

    private sealed class NativeDateJsonConverter : JsonConverter<NativeDateJson>
    {
        public override NativeDateJson Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, NativeDateJson value, JsonSerializerOptions options)
        {
            // An ISO string contains only checked ASCII Date characters. Write
            // it exactly (including a leading '+' on expanded positive years)
            // without changing escaping for any ordinary JSON string.
            writer.WriteRawValue("\"" + value.Iso + "\"", skipInputValidation: true);
        }
    }

    private static TsArrayValue CreateEntryPair(TsValue key, TsValue value)
    {
        var pair = new TsArray(2);
        pair.Add(key);
        pair.Add(value);
        return new TsArrayValue(pair);
    }

    private static string FormatConsoleArgument(TsValue value)
    {
        return value switch
        {
            TsStringValue text => text.Value,
            TsNull => "null",
            TsVoid => "undefined",
            TsBoolValue boolean => boolean.Value ? "true" : "false",
            TsInt32Value integer => integer.Value.ToString(CultureInfo.InvariantCulture),
            TsInt64Value integer => integer.Value.ToString(CultureInfo.InvariantCulture),
            TsUInt64Value integer => integer.Value.ToString(CultureInfo.InvariantCulture),
            TsDecimalValue number => number.Value.ToString(CultureInfo.InvariantCulture),
            TsBigIntValue integer => integer.Value.ToString(CultureInfo.InvariantCulture) + "n",
            // The shared Number formatter canonicalizes negative zero for String and keys.
            TsFloat32Value number => FormatNumber(number.Value),
            TsFloat64Value number => FormatNumber(number.Value),
            _ => value.ToString()
        };

        static string FormatNumber(double number) =>
            BitConverter.DoubleToInt64Bits(number) == long.MinValue
                ? "-0"
                : Uint8ArrayOperations.CanonicalNumberText(number);
    }

    private static TsValue Num(double value) => TsValue.FromFloat64(value);

    private static TsValue Bool(bool value) => new TsBoolValue(value);

    private static double ToArrayInteger(double number) =>
        double.IsNaN(number) || number == 0 ? 0 : Math.Truncate(number);

    private static bool TryArrayPrimitiveInteger(TsValue value, out double integer)
    {
        switch (value)
        {
            case TsStringValue text: integer = ToArrayInteger(EcmaNumberText.Parse(text.Value)); return true;
            case TsInt32Value n: integer = n.Value; return true;
            case TsFloat64Value n: integer = ToArrayInteger(n.Value); return true;
            case TsBoolValue b: integer = b.Value ? 1 : 0; return true;
            case TsNull or TsVoid: integer = 0; return true;
            default: integer = 0; return false;
        }
    }

    private static int ArrayIPosition(TsValue value, int length) =>
        TryArrayPrimitiveInteger(value, out double index)
            ? RelativeArrayIndex(index, length)
            : Normalize(I(value), length);

    private static double ArrayDPosition(TsValue value) =>
        TryArrayPrimitiveInteger(value, out double index) ? index : ToArrayInteger(D(value));

    private static int FillIndex(TsValue value, int length) =>
        RelativeArrayIndex(ArrayDPosition(value), length);

    private static int RelativeArrayIndex(double index, int length)
    {
        if (index < 0)
            return index <= -length ? 0 : (int)(length + index);
        return index >= length ? length : (int)index;
    }

    private static int Normalize(int index, int length)
    {
        if (index < 0) index += length;
        return Math.Clamp(index, 0, length);
    }

    private static int IndexOf(TsArray arr, TsValue value, bool sameValueZero = false, int start = 0)
    {
        for (int i = start; i < arr.Count; i++)
        {
            ExecutionContext.Poll(i - start);
            // includes reads holes as Void; indexOf searches only present slots.
            if (!sameValueZero && arr.IsHole(i)) continue;
            var item = arr.Get(i);
            if (sameValueZero ? SameValueZero(item, value) : Interpreter.StrictEquals(item, value))
                return i;
        }
        return -1;
    }

    internal static bool SameValueZero(TsValue left, TsValue right) =>
        Interpreter.StrictEquals(left, right) || (IsNumericNaN(left) && IsNumericNaN(right));

    private static bool IsNumericNaN(TsValue value) => value switch
    {
        TsFloat32Value number => float.IsNaN(number.Value),
        TsFloat64Value number => double.IsNaN(number.Value),
        _ => false,
    };

    private static string JsonStringify(TsValue value)
    {
        // Project the entire graph first: a projection failure, including a cycle,
        // always takes precedence over any independent backend depth failure.
        var projected = ToJsonCompatible(value, new HashSet<object>(ReferenceEqualityComparer.Instance), 0);
        var output = new StringBuilder();
        bool needsLegacyDepthGuard = false;
        WriteJsonValue(output, projected, 0, ref needsLegacyDepthGuard);
        if (needsLegacyDepthGuard)
        {
            try { _ = JsonSerializer.Serialize(projected, LegacyJsonDepthOptions); }
            catch (JsonException) { throw ScriptRangeError(JsonDepthExceededMessage); }
        }
        return output.ToString();
    }

    private static void WriteJsonValue(StringBuilder output, object? value, int depth, ref bool needsLegacyDepthGuard)
    {
        ExecutionContext.Running?.CheckCancellation();
        EngineCeilings.StringLength(output.Length);
        switch (value)
        {
            case null: output.Append("null"); break;
            case bool boolean: output.Append(boolean ? "true" : "false"); break;
            case byte number: output.Append(number.ToString(CultureInfo.InvariantCulture)); break;
            case int number: output.Append(number.ToString(CultureInfo.InvariantCulture)); break;
            case long number: output.Append(number.ToString(CultureInfo.InvariantCulture)); break;
            case ulong number: output.Append(number.ToString(CultureInfo.InvariantCulture)); break;
            case decimal number: output.Append(number.ToString(CultureInfo.InvariantCulture)); break;
            case float number: output.Append(Uint8ArrayOperations.CanonicalNumberText((double)number)); break;
            case double number: output.Append(Uint8ArrayOperations.CanonicalNumberText(number)); break;
            case string text: WriteJsonString(output, text); break;
            case NativeDateJson date: WriteJsonString(output, date.Iso); break;
            case List<object?> elements:
                output.Append('[');
                for (int i = 0; i < elements.Count; i++)
                {
                    if (i > 0) output.Append(',');
                    WriteJsonValue(output, elements[i], depth + 1, ref needsLegacyDepthGuard);
                }
                output.Append(']');
                break;
            case Dictionary<string, object?> properties:
                output.Append('{');
                bool first = true;
                foreach (var (key, member) in properties)
                    WriteJsonMember(output, key, member, depth, ref first, ref needsLegacyDepthGuard);
                output.Append('}');
                break;
            case OrderedDictionary ordered:
                // Only a Uint8Array can add an object beyond the guarded projection limit.
                // An empty terminal object has no byte write at the backend limit. For a
                // nonempty one, validate using the old backend so exception/path stay exact;
                // its text is never returned.
                if (depth == JsonCompositeDepthLimit && ordered.Count != 0)
                    needsLegacyDepthGuard = true;
                output.Append('{');
                bool firstOrdered = true;
                foreach (DictionaryEntry entry in ordered)
                    WriteJsonMember(output, (string)entry.Key, entry.Value, depth, ref firstOrdered, ref needsLegacyDepthGuard);
                output.Append('}');
                break;
            default:
                throw new InvalidOperationException("Unexpected JSON projection");
        }
    }

    private static void WriteJsonMember(StringBuilder output, string key, object? member, int depth,
        ref bool first, ref bool needsLegacyDepthGuard)
    {
        if (!first) output.Append(',');
        first = false;
        WriteJsonString(output, key);
        output.Append(':');
        WriteJsonValue(output, member, depth + 1, ref needsLegacyDepthGuard);
    }

    private static void WriteJsonString(StringBuilder output, string text)
    {
        output.Append('"');
        for (int index = 0; index < text.Length; index++)
        {
            ExecutionContext.Poll(index);
            char unit = text[index];
            switch (unit)
            {
                case '"': output.Append("\\\""); break;
                case '\\': output.Append("\\\\"); break;
                case '\b': output.Append("\\b"); break;
                case '\t': output.Append("\\t"); break;
                case '\n': output.Append("\\n"); break;
                case '\f': output.Append("\\f"); break;
                case '\r': output.Append("\\r"); break;
                default:
                    if (char.IsHighSurrogate(unit) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
                    {
                        output.Append(unit);
                        output.Append(text[++index]);
                    }
                    else if (unit < '\u0020' || char.IsSurrogate(unit))
                    {
                        const string hex = "0123456789abcdef";
                        output.Append("\\u");
                        output.Append(hex[unit >> 12]);
                        output.Append(hex[(unit >> 8) & 0xf]);
                        output.Append(hex[(unit >> 4) & 0xf]);
                        output.Append(hex[unit & 0xf]);
                    }
                    else
                    {
                        output.Append(unit);
                    }
                    break;
            }
        }
        output.Append('"');
    }

    private static object? ToJsonCompatible(TsValue value, HashSet<object> ancestors, int depth)
    {
        ExecutionContext.Running?.CheckCancellation(); // shared references expand without an instruction
        return value switch
        {
        TsVoid => null,
        TsNull => null,
        // RT-97: JSON has no functions; a method read as a value is left out of objects, as by node.
        TsFunctionValue { IsMethodValue: true } => null,
        TsBoolValue boolean => boolean.Value,
        TsInt32Value number => number.Value,
        TsInt64Value number => number.Value,
        TsUInt64Value number => number.Value,
        TsBigIntValue number => number.Value.ToString(CultureInfo.InvariantCulture),
        TsFloat32Value number => float.IsFinite(number.Value) ? (object)(number.Value == 0f ? 0f : number.Value) : null,
        TsFloat64Value number => double.IsFinite(number.Value) ? (object)(number.Value == 0d ? 0d : number.Value) : null,
        TsDecimalValue number => number.Value,
        TsStringValue text => text.Value,
        TsArrayValue array => ConvertComposite(array.Value, ancestors, depth, () =>
            Enumerable.Range(0, array.Value.Count)
                .Select(index => ToJsonCompatible(array.Value.Get(index), ancestors, depth + 1))
                .ToList()),
        TsUint8ArrayValue bytes => ConvertJsonUint8Array(bytes),
        TsMapValue map => ConvertComposite(map.Value, ancestors, depth, () =>
            map.Value.Entries.ToDictionary(
                entry => S(entry.Key),
                entry => ToJsonCompatible(entry.Value, ancestors, depth + 1),
                StringComparer.Ordinal)),
        TsSetValue set => ConvertComposite(set.Value, ancestors, depth, () =>
            set.Value.Entries
                .Select(v => ToJsonCompatible(v, ancestors, depth + 1))
                .ToList()),
        TsObjectValue date when NativeDate.TryGetTimestamp(date, out double timestamp) =>
            double.IsNaN(timestamp) ? null : new NativeDateJson(NativeDate.FormatIso(timestamp)),
        TsObjectValue obj => ConvertComposite(obj.Value, ancestors, depth, () =>
        {
            var members = obj.Value.Fields.Where(pair => pair.Value is not (TsVoid or TsFunctionValue { IsMethodValue: true }) &&
                !ErrorMembers.IsHiddenKey(obj.Value, pair.Key)).ToDictionary(
                pair => pair.Key,
                pair => ToJsonCompatible(pair.Value, ancestors, depth + 1),
                StringComparer.Ordinal);
            return string.Equals(obj.Value.TypeName, "Object", StringComparison.Ordinal)
                ? OrderJsonObjectMembers(members)
                : members;
        }),
        _ => value.ToString()
        };
    }

    private static OrderedDictionary ConvertJsonUint8Array(TsUint8ArrayValue bytes)
    {
        var members = new OrderedDictionary(bytes.Length, StringComparer.Ordinal);
        for (var index = 0; index < bytes.Length; index++, ExecutionContext.Poll(index))
            members.Add(index.ToString(CultureInfo.InvariantCulture), bytes.Get(index));
        return members;
    }

    private static object OrderJsonObjectMembers(Dictionary<string, object?> members)
    {
        if (members.Count < 2)
            return members;

        var indices = new List<(uint Index, KeyValuePair<string, object?> Member)>();
        var names = new List<KeyValuePair<string, object?>>();
        var needsReordering = false;
        uint previousIndex = 0;
        foreach (var member in members)
        {
            if (uint.TryParse(member.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                && index != uint.MaxValue
                && string.Equals(member.Key, index.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
            {
                needsReordering |= names.Count != 0 || index < previousIndex;
                indices.Add((index, member));
                previousIndex = index;
            }
            else
            {
                names.Add(member);
            }
        }

        if (!needsReordering)
            return members;

        // Preserve converted values and use explicit insertion order for serialization.
        indices.Sort(static (left, right) => left.Index.CompareTo(right.Index));
        var ordered = new OrderedDictionary(members.Count, StringComparer.Ordinal);
        foreach (var entry in indices)
            ordered.Add(entry.Member.Key, entry.Member.Value);
        foreach (var member in names)
            ordered.Add(member.Key, member.Value);
        return ordered;
    }

    // Guarda compartida de las cuatro ramas compuestas de ToJsonCompatible:
    // primero ciclo (el contenedor ya está entre los ancestros), luego
    // profundidad (depth >= 1000). El contenedor se quita en finally para
    // que un mismo objeto referenciado dos veces sin ciclo (diamante) se
    // serialice dos veces.
    private static T ConvertComposite<T>(object container, HashSet<object> ancestors, int depth, Func<T> convert)
    {
        if (ancestors.Contains(container))
            throw new InvalidOperationException("Converting circular structure to JSON");
        // A RangeError whether the cap or the real remaining stack is reached first, so the outcome never depends
        // on the size of the host thread.
        if (depth >= JsonCompositeDepthLimit || !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw ScriptRangeError(JsonDepthExceededMessage);
        ancestors.Add(container);
        try
        {
            return convert();
        }
        finally
        {
            ancestors.Remove(container);
        }
    }

    private static string DescribeValue(TsValue value) => value switch
    {
        TsObjectValue obj => $"object:{obj.Value.TypeName}",
        TsArrayValue => "Array",
        TsMapValue => "Map",
        TsSetValue => "Set",
        TsUint8ArrayValue => "Uint8Array",
        TsFunctionValue fn => $"function:{fn.FunctionName}",
        TsStringValue => "string",
        TsBoolValue => "boolean",
        TsInt32Value => "number:int32",
        TsInt64Value => "bigint:int64",
        TsUInt64Value => "bigint:uint64",
        TsBigIntValue => "bigint",
        TsNull => "null",
        TsVoid => "void",
        _ => value.GetType().Name
    };
}
