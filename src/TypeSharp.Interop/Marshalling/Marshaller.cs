using TypeSharp.VM.Memory;
using System.Numerics;

namespace TypeSharp.Interop.Marshalling;

/// <summary>Switches for how managed values become script values.</summary>
public sealed class MarshalOptions
{
    /// <summary>Today's behaviour: every non-primitive host object is a property bag of its public properties.</summary>
    public static MarshalOptions Default { get; } = new();

    /// <summary>Host <c>IDictionary&lt;string,T&gt;</c>, <c>IReadOnlyDictionary&lt;string,T&gt;</c> and <c>TsDictionary&lt;string,T&gt;</c> become plain script objects of their entries.</summary>
    public static MarshalOptions DictionariesAsObjects { get; } = new() { HostDictionariesAsObjects = true };

    public bool HostDictionariesAsObjects { get; init; }
}

public static class Marshaller
{
    // Containers (host objects and dictionaries) nest at most this deep; a deeper or cyclic host graph is a RangeError.
    private const int MaxMarshalDepth = 128;

    public static TsValue FromManaged(object? value) => FromManaged(value, MarshalOptions.Default);

    public static TsValue FromManaged(object? value, MarshalOptions options) => FromManaged(value, options, 0, null);

    // Registers `container` as an ancestor of everything marshalled below it. Throws a RangeError for a cycle, for
    // nesting beyond MaxMarshalDepth and when the real remaining stack is short; never overflows the host stack.
    private static void EnterContainer(object container, int depth, ref List<object>? path)
    {
        if (depth >= MaxMarshalDepth || !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw TypeSharp.VM.Interpreter.Builtins.ScriptRangeError("Maximum call stack size exceeded");
        path ??= new List<object>();
        foreach (var ancestor in path)
            if (ReferenceEquals(ancestor, container))
                throw TypeSharp.VM.Interpreter.Builtins.ScriptRangeError("Converting circular host object graph");
        path.Add(container);
    }

    private static TsValue FromManaged(object? value, MarshalOptions options, int depth, List<object>? path)
    {
        if (value == null) return TsValue.Null;

        if (value is TsValue tv) return tv;
        if (value is Task task) return FromTask(task, options);
        if (value is ValueTask valueTask) return FromTask(valueTask.AsTask(), options);

        var runtimeType = value.GetType();
        if (runtimeType.IsGenericType && runtimeType.GetGenericTypeDefinition() == typeof(ValueTask<>))
            return FromTask(ConvertGenericValueTaskToTask(value), options);

        return value switch
        {
            bool b => new TsBoolValue(b),
            int i => TsValue.FromInt32(i),
            long l => TsValue.FromInt64(l),
            ulong ul => TsValue.FromUInt64(ul),
            uint ui => TsValue.FromInt64(ui),
            ushort us => TsValue.FromInt32(us),
            short s => TsValue.FromInt32(s),
            byte bt => TsValue.FromInt32(bt),
            sbyte sbt => TsValue.FromInt32(sbt),
            float f => TsValue.FromFloat32(f),
            double d => TsValue.FromFloat64(d),
            decimal dec => TsValue.FromDecimal(dec),
            BigInteger bi => TsValue.FromBigInt(bi),
            string str => TsValue.FromString(str),
            Guid g => TsValue.FromString(g.ToString()),
            DateTime dt => TsValue.FromString(dt.ToString("O")),
            DateTimeOffset dto => TsValue.FromString(dto.ToString("O")),
            byte[] bytes => FromByteArray(bytes),
            _ => options.HostDictionariesAsObjects && TryWrapDictionary(value, options, depth, path, out var dictionary)
                ? dictionary
                : WrapAsObject(value, options, depth, path),
        };
    }

    public static TsValue Await(TsValue value, CancellationToken cancellationToken = default) =>
        value is TsPromiseValue promise ? promise.Await(cancellationToken) : value;

    public static async Task<TsValue> AwaitAsync(TsValue value, CancellationToken cancellationToken = default)
    {
        if (value is not TsPromiseValue promise)
            return value;

        var resolved = await promise.AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
        return resolved ?? TsValue.Void;
    }

    private static TsValue FromTask(Task task, MarshalOptions options)
    {
        return TsValue.FromPromise(AwaitManagedTaskAsync(task, options));
    }

    private static Task ConvertGenericValueTaskToTask(object valueTask)
    {
        var asTask = valueTask.GetType().GetMethod("AsTask", Type.EmptyTypes)
            ?? throw new InvalidOperationException($"ValueTask type '{valueTask.GetType()}' does not expose AsTask()");
        return (Task)asTask.Invoke(valueTask, null)!;
    }

    private static async Task<TsValue?> AwaitManagedTaskAsync(Task task, MarshalOptions options)
    {
        await task.ConfigureAwait(false);

        Type? taskType = task.GetType();
        while (taskType != null && (!taskType.IsGenericType || taskType.GetGenericTypeDefinition() != typeof(Task<>)))
            taskType = taskType.BaseType;

        if (taskType == null || taskType.GetGenericArguments()[0].FullName == "System.Threading.Tasks.VoidTaskResult")
            return TsValue.Void;

        var result = taskType.GetProperty("Result")?.GetValue(task);
        return FromManaged(result, options, 0, null);
    }

    private const int MaxDictionaryDepth = 64;

    // Entries of a string-keyed host dictionary as a plain script object, in the dictionary's own enumeration
    // order. Entries with a null key or a runtime-private key are dropped; null values stay `null`.
    private static bool TryWrapDictionary(object value, MarshalOptions options, int depth, List<object>? path, out TsValue wrapped)
    {
        wrapped = TsValue.Null;
        var type = value.GetType();
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(TypeSharp.Runtime.Collections.TsDictionary<,>) &&
            type.GetGenericArguments()[0] == typeof(string))
            value = type.GetMethod(nameof(TypeSharp.Runtime.Collections.TsDictionary<string, object>.AsReadOnly))!.Invoke(value, null)!;

        bool stringKeyed = false;
        foreach (var contract in value.GetType().GetInterfaces())
        {
            if (!contract.IsGenericType) continue;
            var definition = contract.GetGenericTypeDefinition();
            if ((definition == typeof(IDictionary<,>) || definition == typeof(IReadOnlyDictionary<,>)) &&
                contract.GetGenericArguments()[0] == typeof(string))
            {
                stringKeyed = true;
                break;
            }
        }
        if (!stringKeyed || value is not System.Collections.IEnumerable entries) return false;

        var obj = new TsObject("Object");
        if (depth >= MaxDictionaryDepth)
        {
            wrapped = TsValue.FromString(value.ToString() ?? "");
            return true;
        }
        EnterContainer(value, depth, ref path);
        try
        {
            System.Reflection.PropertyInfo? keyProperty = null, valueProperty = null;
            foreach (var entry in entries)
            {
                if (entry == null) continue;
                var entryType = entry.GetType();
                keyProperty ??= entryType.GetProperty("Key");
                valueProperty ??= entryType.GetProperty("Value");
                if (keyProperty?.GetValue(entry) is not string key || key.StartsWith("\uE000private:", StringComparison.Ordinal))
                    continue;
                obj.SetField(key, FromManaged(valueProperty?.GetValue(entry), options, depth + 1, path));
            }
        }
        finally { path!.RemoveAt(path.Count - 1); }
        wrapped = new TsObjectValue(obj);
        return true;
    }

    private static TsValue WrapAsObject(object value, MarshalOptions options, int depth, List<object>? path)
    {
        EnterContainer(value, depth, ref path);
        try { return WrapProperties(value, options, depth, path!); }
        finally { path!.RemoveAt(path.Count - 1); }
    }

    private static TsValue WrapProperties(object value, MarshalOptions options, int depth, List<object> path)
    {
        var obj = new TsObject(value.GetType().Name);
        var type = value.GetType();
        var properties = type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

        foreach (var prop in properties)
        {
            if (prop.CanRead && prop.GetIndexParameters().Length == 0)
            {
                try
                {
                    var propValue = prop.GetValue(value);
                    obj.SetField(prop.Name, FromManaged(propValue, options, depth + 1, path));
                }
                catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is OperationCanceledException cancelled)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cancelled).Throw();
                }
                // A throwing property reads as null, but the depth/cycle RangeError of a deeper level and a
                // cancellation must surface.
                catch (Exception ex) when (ex is not TsThrownException and not OperationCanceledException)
                {
                    obj.SetField(prop.Name, TsValue.Null);
                }
            }
        }

        return new TsObjectValue(obj);
    }

    private static TsValue FromByteArray(byte[] bytes)
    {
        var copy = new byte[bytes.Length];
        Array.Copy(bytes, copy, copy.Length);
        return new TsUint8ArrayValue(copy);
    }

    // RT-27: exact script results (`/` and `%` give an Int64 carrier, or a Float64) used to fall through to 0 for
    // int/short/ushort/byte/sbyte (and Float64 to uint). Only those previously unhandled carriers land here; every
    // pre-existing conversion above (including the unchecked wrap of Int32/Int64/BigInt) is untouched.
    // Fractions truncate toward zero; NaN, Infinity or an out-of-range value throws OverflowException, which the
    // script host boundary reports as a catchable RangeError. Non-numeric values keep the historical default.
    private static T ExactNumber<T>(TsValue value, decimal min, decimal max, Func<decimal, T> cast, T fallback)
    {
        decimal d;
        switch (value)
        {
            case TsInt64Value l: d = l.Value; break;
            case TsFloat64Value f:
                if (!double.IsFinite(f.Value) || Math.Abs(f.Value) >= 7.9e28)
                    throw new OverflowException($"Cannot convert script number {TypeSharp.Syntax.NumberFormatting.ToJsString(f.Value)} to {typeof(T).Name}");
                d = decimal.Truncate((decimal)f.Value);
                break;
            default: return fallback;
        }
        if (d < min || d > max)
            throw new OverflowException($"Script number {d.ToString(System.Globalization.CultureInfo.InvariantCulture)} is outside the range of {typeof(T).Name}");
        return cast(d);
    }


    public static object? ToManaged(TsValue value, Type targetType)
    {
        if (value is TsPromiseValue promise)
        {
            if (targetType == typeof(Task))
                return promise.AsTask();
            if (targetType.IsGenericType && targetType.GetGenericTypeDefinition() == typeof(Task<>))
                return ConvertPromiseToGenericTask(promise, targetType.GetGenericArguments()[0]);
            if (targetType == typeof(ValueTask))
                return new ValueTask(promise.AsTask());
            if (targetType.IsGenericType && targetType.GetGenericTypeDefinition() == typeof(ValueTask<>))
                return ConvertPromiseToGenericValueTask(promise, targetType.GetGenericArguments()[0]);

            value = promise.Await();
        }

        if (value is TsNull) return null;
        if (value is TsVoid) return null;

        if (targetType == typeof(TsValue))
            return value;

        if (targetType == typeof(object))
            return value.RawValue ?? value.ToString();

        if (targetType == typeof(bool) || targetType == typeof(bool?))
            return value is TsBoolValue bv ? bv.Value : false;

        if (targetType == typeof(int) || targetType == typeof(int?))
            return value is TsInt32Value iv ? iv.Value :
                   value is TsFloat32Value single ? ((double)single.Value >= int.MinValue && (double)single.Value <= int.MaxValue ? (int)single.Value : 0) :
                   ExactNumber(value, int.MinValue, int.MaxValue, v => (int)v, 0);

        if (targetType == typeof(long) || targetType == typeof(long?))
            return value is TsInt64Value lv ? lv.Value :
                   value is TsBigIntValue biv ? (long)biv.Value :
                   value is TsInt32Value iv ? iv.Value :
                   value is TsFloat64Value dv ? TypeSharp.Syntax.NumericConversion.SaturatingToInt64(dv.Value) : 0L;

        if (targetType == typeof(ulong) || targetType == typeof(ulong?))
            return value is TsUInt64Value uv ? uv.Value :
                   value is TsBigIntValue biv ? (ulong)biv.Value :
                   value is TsInt64Value lv ? (ulong)lv.Value :
                   value is TsInt32Value iv ? (ulong)iv.Value :
                   value is TsFloat64Value dv ? TypeSharp.Syntax.NumericConversion.SaturatingToUInt64(dv.Value) : 0UL;

        if (targetType == typeof(uint) || targetType == typeof(uint?))
            return value is TsInt32Value iv ? (uint)iv.Value :
                   value is TsBigIntValue biv ? (uint)biv.Value :
                   value is TsInt64Value lv ? (uint)lv.Value :
                   ExactNumber(value, uint.MinValue, uint.MaxValue, v => (uint)v, 0U);

        if (targetType == typeof(short) || targetType == typeof(short?))
            return value is TsInt32Value iv ? (short)iv.Value : ExactNumber(value, short.MinValue, short.MaxValue, v => (short)v, (short)0);

        if (targetType == typeof(ushort) || targetType == typeof(ushort?))
            return value is TsInt32Value iv ? (ushort)iv.Value : ExactNumber(value, ushort.MinValue, ushort.MaxValue, v => (ushort)v, (ushort)0);

        if (targetType == typeof(byte) || targetType == typeof(byte?))
            return value is TsInt32Value iv ? (byte)iv.Value : ExactNumber(value, byte.MinValue, byte.MaxValue, v => (byte)v, (byte)0);

        if (targetType == typeof(sbyte) || targetType == typeof(sbyte?))
            return value is TsInt32Value iv ? (sbyte)iv.Value : ExactNumber(value, sbyte.MinValue, sbyte.MaxValue, v => (sbyte)v, (sbyte)0);

        if (targetType == typeof(float) || targetType == typeof(float?))
            return value is TsFloat32Value fv ? fv.Value :
                   value is TsFloat64Value dv ? (float)dv.Value :
                   value is TsInt32Value iv ? iv.Value :
                   value is TsInt64Value lv ? lv.Value :
                   value is TsBigIntValue biv ? (float)biv.Value :
                   value is TsUInt64Value uv ? uv.Value : 0f;

        if (targetType == typeof(double) || targetType == typeof(double?))
            return value is TsFloat64Value dv ? dv.Value :
                   value is TsFloat32Value fv ? fv.Value :
                   value is TsInt32Value iv ? iv.Value :
                   value is TsInt64Value lv ? lv.Value :
                   value is TsUInt64Value uv ? uv.Value :
                   value is TsBigIntValue biv ? (double)biv.Value :
                   value is TsDecimalValue decv ? (double)decv.Value : 0.0;

        if (targetType == typeof(decimal) || targetType == typeof(decimal?))
            return value is TsDecimalValue decv ? decv.Value :
                   value is TsFloat64Value dv ? (decimal)dv.Value :
                   value is TsFloat32Value fv ? (decimal)fv.Value :
                   value is TsInt32Value iv ? iv.Value :
                   value is TsInt64Value lv ? lv.Value :
                   value is TsBigIntValue biv ? (decimal)biv.Value :
                   value is TsUInt64Value uv ? uv.Value : 0m;

        if (targetType == typeof(BigInteger) || targetType == typeof(BigInteger?))
            return value is TsBigIntValue biv ? biv.Value :
                   value is TsUInt64Value uv ? new BigInteger(uv.Value) :
                   value is TsInt64Value lv ? new BigInteger(lv.Value) :
                   value is TsInt32Value iv ? new BigInteger(iv.Value) : BigInteger.Zero;

        if (targetType == typeof(string))
            return value is TsStringValue sv ? sv.Value : value.ToString();

        if (targetType == typeof(Guid) || targetType == typeof(Guid?))
        {
            if (value is TsStringValue sv && Guid.TryParse(sv.Value, out var g))
                return g;
            return Guid.Empty;
        }

        if (targetType == typeof(DateTime) || targetType == typeof(DateTime?))
        {
            if (value is TsStringValue utc && utc.Value.Length == 28 && utc.Value[^1] == 'Z' &&
                DateTime.TryParseExact(utc.Value, "O", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var roundTripUtc))
                return roundTripUtc;

            if (value is TsStringValue sv && DateTime.TryParse(sv.Value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dt))
                return dt;
            return DateTime.MinValue;
        }

        if (targetType == typeof(DateTimeOffset) || targetType == typeof(DateTimeOffset?))
        {
            if (value is TsStringValue sv && DateTimeOffset.TryParse(sv.Value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dto))
                return dto;
            return DateTimeOffset.MinValue;
        }

        if (targetType == typeof(byte[]))
        {
            if (value is TsUint8ArrayValue bytesValue)
            {
                var copy = new byte[bytesValue.Length];
                for (int i = 0; i < copy.Length; i++)
                    copy[i] = bytesValue.Get(i);
                return copy;
            }

            if (value is TsArrayValue arr)
            {
                var bytes = new byte[arr.Value.Count];
                for (int i = 0; i < arr.Value.Count; i++)
                    bytes[i] = Convert.ToByte(ToManaged(arr.Value.Get(i), typeof(byte)));
                return bytes;
            }

            if (value is TsStringValue sv)
                return Convert.FromBase64String(sv.Value);
            return Array.Empty<byte>();
        }

        return value.ToString();
    }

    public static async Task<object?> ToManagedAsync(TsValue value, Type targetType, CancellationToken cancellationToken = default)
    {
        var resolved = await AwaitAsync(value, cancellationToken).ConfigureAwait(false);
        return ToManaged(resolved, targetType);
    }

    private static object ConvertPromiseToGenericTask(TsPromiseValue promise, Type resultType)
    {
        var method = typeof(Marshaller)
            .GetMethod(nameof(ConvertPromiseToGenericTaskCore), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(resultType);
        return method.Invoke(null, new object[] { promise })!;
    }

    private static async Task<T> ConvertPromiseToGenericTaskCore<T>(TsPromiseValue promise)
    {
        var resolved = await promise.AsTask().ConfigureAwait(false) ?? TsValue.Void;
        return (T)(ToManaged(resolved, typeof(T)) ?? default(T)!);
    }

    private static object ConvertPromiseToGenericValueTask(TsPromiseValue promise, Type resultType)
    {
        var method = typeof(Marshaller)
            .GetMethod(nameof(ConvertPromiseToGenericValueTaskCore), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(resultType);
        return method.Invoke(null, new object[] { promise })!;
    }

    private static async ValueTask<T> ConvertPromiseToGenericValueTaskCore<T>(TsPromiseValue promise)
    {
        var resolved = await promise.AsTask().ConfigureAwait(false) ?? TsValue.Void;
        return (T)(ToManaged(resolved, typeof(T)) ?? default(T)!);
    }

    public static TsValue[] FromManagedArray(object?[] args, Type[] parameterTypes)
    {
        var result = new TsValue[args.Length];
        for (int i = 0; i < args.Length; i++)
        {
            result[i] = FromManaged(args[i]);
        }
        return result;
    }

    public static object?[] ToManagedArray(TsValue[] values, Type[] parameterTypes)
    {
        var result = new object?[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            if (i < parameterTypes.Length)
                result[i] = ToManaged(values[i], parameterTypes[i]);
            else
                result[i] = ToManaged(values[i], typeof(object));
        }
        return result;
    }
}
