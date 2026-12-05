using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using TypeSharp.VM.Bytecode;
using NativeObjectKeys = TypeSharp.VM.Interpreter.NativeObjectKeys;

namespace TypeSharp.VM.Memory;

public abstract class TsValue
{
    public abstract TsValueType ValueType { get; }
    public abstract object? RawValue { get; }

    public static readonly TsNull Null = new();
    public static readonly TsVoid Void = new();

    public static TsValue FromInt32(int value) => new TsInt32Value(value);
    public static TsValue FromInt64(long value) => new TsInt64Value(value);
    public static TsValue FromUInt64(ulong value) => new TsUInt64Value(value);
    public static TsValue FromBigInt(BigInteger value) => new TsBigIntValue(value);
    public static TsValue FromFloat32(float value) => new TsFloat32Value(value);
    public static TsValue FromFloat64(double value) => new TsFloat64Value(value);
    public static TsValue FromString(string value) => new TsStringValue(value);
    public static TsValue FromBool(bool value) => new TsBoolValue(value);
    public static TsValue FromObject(TsObject value) => new TsObjectValue(value);
    public static TsValue FromDecimal(decimal value) => new TsDecimalValue(value);
    public static TsValue FromUint8Array(byte[] value) => new TsUint8ArrayValue(value);
    public static TsValue FromPromise(Task<TsValue?> task) => new TsPromiseValue(task);
    public static TsValue FromRegex(string pattern, string flags) => new TsRegexValue(pattern, flags);
    public static TsValue FromGenerator(TsArray values) => new TsGeneratorValue(values);
    public static TsValue FromNull() => Null;

    // JS ToString(-0) is "0"; .NET prints "-0". Object.is / 1/x keep the sign on the carrier.
    public override string ToString() => RawValue switch
    {
        double d => TypeSharp.Syntax.NumberFormatting.ToJsString(d),
        float f => TypeSharp.Syntax.NumberFormatting.ToJsString(f),
        null => "null",
        IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        var raw => raw.ToString() ?? "null"
    };
}

public enum TsValueType
{
    Void, Null, Bool, Int32, Int64, UInt64, BigInt, Float32, Float64, Decimal, String, Object, Array, Map, Set, Uint8Array, Promise, Regex, Generator
}

public sealed class TsVoid : TsValue
{
    public TsVoid() { }
    // RT-58: the value of a `let f = <arrow>` binding before its initialiser ran. It IS a TsVoid, so a
    // leaked sentinel behaves as `undefined`; only the call-failure branches and Tdz::<check> look at the name.
    internal TsVoid(string tdzName) { TdzName = tdzName; }
    internal string? TdzName { get; }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, TsVoid> Uninitialised = new();
    internal static TsVoid Uninitialized(string name) => Uninitialised.GetOrAdd(name, static n => new TsVoid(n));
    public override TsValueType ValueType => TsValueType.Void;
    public override object? RawValue => null;
}

public sealed class TsNull : TsValue
{
    public override TsValueType ValueType => TsValueType.Null;
    public override object? RawValue => null;
}

public sealed class TsBoolValue : TsValue
{
    public bool Value { get; }
    public override TsValueType ValueType => TsValueType.Bool;
    public override object? RawValue => Value;
    public TsBoolValue(bool value) => Value = value;
}

public sealed class TsInt32Value : TsValue
{
    public int Value { get; }
    public override TsValueType ValueType => TsValueType.Int32;
    public override object? RawValue => Value;
    public TsInt32Value(int value) => Value = value;
}

public sealed class TsInt64Value : TsValue
{
    public long Value { get; }
    public override TsValueType ValueType => TsValueType.Int64;
    public override object? RawValue => Value;
    public TsInt64Value(long value) => Value = value;
}

public sealed class TsUInt64Value : TsValue
{
    public ulong Value { get; }
    public override TsValueType ValueType => TsValueType.UInt64;
    public override object? RawValue => Value;
    public TsUInt64Value(ulong value) => Value = value;
}

public sealed class TsBigIntValue : TsValue
{
    public BigInteger Value { get; }
    public override TsValueType ValueType => TsValueType.BigInt;
    public override object? RawValue => Value;
    public TsBigIntValue(BigInteger value) => Value = value;
}

public sealed class TsFloat32Value : TsValue
{
    public float Value { get; }
    public override TsValueType ValueType => TsValueType.Float32;
    public override object? RawValue => Value;
    public TsFloat32Value(float value) => Value = value;
}

public sealed class TsFloat64Value : TsValue
{
    public double Value { get; }
    public override TsValueType ValueType => TsValueType.Float64;
    public override object? RawValue => Value;
    public TsFloat64Value(double value) => Value = value;
}

public sealed class TsDecimalValue : TsValue
{
    public decimal Value { get; }
    public override TsValueType ValueType => TsValueType.Decimal;
    public override object? RawValue => Value;
    public TsDecimalValue(decimal value) => Value = value;
}

public sealed class TsStringValue : TsValue
{
    public string Value { get; }
    public override TsValueType ValueType => TsValueType.String;
    public override object? RawValue => Value;
    public TsStringValue(string value) => Value = value;
}

public sealed class TsObjectValue : TsValue
{
    public TsObject Value { get; }
    public override TsValueType ValueType => TsValueType.Object;
    public override object? RawValue => Value;
    public TsObjectValue(TsObject value) => Value = value;
}

public sealed class TsArrayValue : TsValue
{
    public TsArray Value { get; }
    public override TsValueType ValueType => TsValueType.Array;
    public override object? RawValue => Value;
    public TsArrayValue(TsArray value) => Value = value;

    // Only the native matcher can supply the metadata for this array wrapper.
    internal TsArrayValue(TsArray value, TsValue matchIndex, TsStringValue matchInput) : this(value)
    {
        MatchIndex = matchIndex;
        MatchInput = matchInput;
    }

    private TsValue? MatchIndex { get; }
    private TsStringValue? MatchInput { get; }

    internal bool HasMatchProperty(string name) => MatchInput is not null && name is "index" or "input" or "groups" or "length";

    internal TsValue? ReadMatchProperty(string name) => MatchInput is null ? null : name switch
    {
        "index" => MatchIndex,
        "input" => MatchInput,
        "groups" => Void,
        "length" => FromInt32(Value.Count),
        _ => null,
    };
}

public sealed class TsUint8ArrayValue : TsValue
{
    private readonly byte[] _backing;
    private readonly int _offset;
    private readonly bool _isView;

    /// <summary>
    /// Returns the original live storage for a root, or a fresh copy of just
    /// the logical bytes for a view (including full-size and empty views).
    /// </summary>
    public byte[] Value => _isView ? CopyBytes() : _backing;
    public override TsValueType ValueType => TsValueType.Uint8Array;
    public override object? RawValue => Value;
    public int Length { get; }

    /// <summary>Wraps the supplied bytes without copying.</summary>
    public TsUint8ArrayValue(byte[] value)
    {
        _backing = value ?? Array.Empty<byte>();
        Length = _backing.Length;
    }

    private TsUint8ArrayValue(byte[] backing, int offset, int length)
    {
        _backing = backing;
        _offset = offset;
        Length = length;
        _isView = true;
    }

    private Span<byte> Window => _backing.AsSpan(_offset, Length);

    public byte Get(int index) =>
        index >= 0 && index < Length ? _backing[_offset + index] : (byte)0;

    public void Set(int index, TsValue value)
    {
        if (index < 0 || index >= Length) return;
        SetByte(index, Uint8ArrayOperations.ToUint8(value));
    }

    internal void SetByte(int index, byte value) => _backing[_offset + index] = value;

    public TsUint8ArrayValue Slice(int start, int end)
    {
        start = Math.Clamp(start, 0, Length);
        end = Math.Clamp(end, start, Length);
        var bytes = new byte[end - start];
        Window.Slice(start, bytes.Length).CopyTo(bytes);
        return new TsUint8ArrayValue(bytes);
    }

    internal TsUint8ArrayValue Subarray(int start, int end) =>
        new(_backing, _offset + start, end - start);

    internal byte[] CopyBytes()
    {
        // Span.ToArray can return a shared singleton for a zero-length view.
        var bytes = new byte[Length];
        Window.CopyTo(bytes);
        return bytes;
    }

    internal void Reverse() => Window.Reverse();

    internal void FillBytes(int start, int count, byte value) => Window.Slice(start, count).Fill(value);

    internal void CopyWithin(int target, int start, int count)
    {
        var window = Window;
        window.Slice(start, count).CopyTo(window.Slice(target, count));
    }

    internal void CopyTo(TsUint8ArrayValue target, int start) =>
        Window.CopyTo(target.Window.Slice(start, Length)); // Overlap-safe in both directions.

    /// <summary>The bytes in decimal, joined by commas.</summary>
    /// <exception cref="InvalidOperationException">A running script has a memory quota with no room left for the text.</exception>
    public override string ToString()
    {
        // RT-85: up to four characters a byte, so a running script with a quota must have room for them first.
        Interpreter.ExecutionContext.AdmitText(TextLength);
        return FormatText();
    }

    internal long TextLength
    {
        get
        {
            long units = Math.Max(0, Length - 1);
            foreach (byte value in Window) units += value >= 100 ? 3 : value >= 10 ? 2 : 1;
            return units;
        }
    }

    // For a caller that has made room for TextLength characters.
    internal string FormatText()
    {
        long units = TextLength;
        if (units == 0) return string.Empty;
        Interpreter.EngineCeilings.StringLength(units);
        return string.Create((int)units, this, static (text, source) =>
        {
            var bytes = source.Window;
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i > 0)
                {
                    text[0] = ',';
                    text = text[1..];
                }
                bytes[i].TryFormat(text, out int written, provider: System.Globalization.CultureInfo.InvariantCulture);
                text = text[written..];
            }
        });
    }

    // The text for an exception message or snapshot: the leading bytes of a long array.
    internal string DiagnosticText() => Length <= DiagnosticBytes
        ? FormatText()
        : new TsUint8ArrayValue(_backing, _offset, DiagnosticBytes).FormatText() + ",...";

    private const int DiagnosticBytes = 1 << 14;
}

// First-class function reference: names a function in the executing module.
// A closure additionally carries the boxes of its captured variables; the VM
// installs them after the declared parameters when the function is invoked.
public sealed class TsFunctionValue : TsValue
{
    public string FunctionName { get; }
    public TsValue[] Captured { get; }
    public override TsValueType ValueType => TsValueType.Object;
    public override object? RawValue => FunctionName;

    public TsFunctionValue(string functionName, TsValue[]? captured = null)
    {
        FunctionName = functionName;
        Captured = captured ?? Array.Empty<TsValue>();
    }

    // RT-97: a method of a script class instance read as a value. It runs its script function whatever
    // its name, takes the receiver of a call that has one, and equal reads are one Set or Map key.
    internal bool IsMethodValue { get; set; }

    // Used only by String conversion, not ordinary callable dispatch or equality.
    internal object? TaggedTarget { get; set; }
    internal (object Context, object Image, object Target)? TypedDotCallable { get; init; }
    internal object? TaggedRealm { get; set; }
    internal object? StringImage { get; }
    internal object? StringContext { get; }
    internal object? StringTarget { get; }
    internal int StringTargetOrdinal { get; } = -1;
    internal bool StringDeclaredReceiver { get; }

    internal TsFunctionValue(string name, TsValue[]? captured, object image, object context, object target, int ordinal, bool declaredReceiver)
        : this(name, captured)
    {
        StringImage = image;
        StringContext = context;
        StringTarget = target;
        StringTargetOrdinal = ordinal;
        StringDeclaredReceiver = declaredReceiver;
    }

    public override string ToString() => $"[function {TypeSharp.Semantics.Symbols.FunctionNames.DisplayName(FunctionName)}]";
}

public sealed class TsMapValue : TsValue
{
    public TsMap Value { get; }
    public override TsValueType ValueType => TsValueType.Map;
    public override object? RawValue => Value;
    public TsMapValue(TsMap value) => Value = value;
}

public sealed class TsSetValue : TsValue
{
    public TsSet Value { get; }
    public override TsValueType ValueType => TsValueType.Set;
    public override object? RawValue => Value;
    public TsSetValue(TsSet value) => Value = value;
}

public sealed class TsPromiseValue : TsValue
{
    private readonly Task<TsValue?> _task;

    public override TsValueType ValueType => TsValueType.Promise;
    public override object? RawValue => _task;
    public bool IsCompleted => _task.IsCompleted;

    public TsPromiseValue(Task<TsValue?> task)
    {
        _task = task ?? Task.FromResult<TsValue?>(TsValue.Void);
    }

    public static TsPromiseValue Resolved(TsValue? value) =>
        new(Task.FromResult<TsValue?>(value ?? TsValue.Void));

    public TsValue Await(CancellationToken cancellationToken = default)
    {
        try
        {
            var value = _task.WaitAsync(cancellationToken).GetAwaiter().GetResult();
            return value ?? TsValue.Void;
        }
        catch (AggregateException ex) when (ex.InnerException != null)
        {
            throw ex.InnerException;
        }
    }

    public Task<TsValue?> AsTask() => _task;

    public override string ToString() => "[object Promise]";
}

public sealed class TsRegexValue : TsValue
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);

    // The script cursor is not used by the host Regex, RawValue or Test API.
    internal TsValue ScriptLastIndex { get; set; } = FromFloat64(0);
    private Regex? _scriptMatcher;
    internal Regex ScriptMatcher => _scriptMatcher ??= global::TypeSharp.VM.Interpreter.NativeRegex.CreateScriptMatcher(this);

    public string Pattern { get; }
    public string Flags { get; }
    public Regex Regex { get; }
    public override TsValueType ValueType => TsValueType.Regex;
    public override object? RawValue => Regex;

    public TsRegexValue(string pattern, string flags)
    {
        Pattern = pattern;
        Flags = flags;
        Regex = new Regex(pattern, ToOptions(flags), MatchTimeout);
    }

    public bool Test(string input) => Regex.IsMatch(input);

    public override string ToString() => $"/{Pattern}/{Flags}";

    private static RegexOptions ToOptions(string flags)
    {
        var options = RegexOptions.CultureInvariant;
        foreach (var flag in flags)
        {
            options |= flag switch
            {
                'i' => RegexOptions.IgnoreCase,
                'm' => RegexOptions.Multiline,
                's' => RegexOptions.Singleline,
                _ => RegexOptions.None
            };
        }
        return options;
    }
}

public sealed class TsGeneratorValue : TsValue
{
    private readonly TsArray? _legacyValues;
    private int _legacyIndex;

    public override TsValueType ValueType => TsValueType.Generator;
    public override object? RawValue => Frame ?? (object?)_legacyValues;

    public BytecodeModule? Module { get; }
    public CallFrame? Frame { get; }
    public bool Done { get; set; }
    public bool Running { get; set; }
    // RT-52: value produced by the last successful IterOp step.
    internal TsValue LastValue { get; set; } = TsValue.Void;

    public TsGeneratorValue(BytecodeModule module, CallFrame frame)
    {
        Module = module;
        Frame = frame;
    }

    public TsGeneratorValue(TsArray values)
    {
        _legacyValues = values;
    }

    public bool TryNextLegacy(out TsValue value, out bool done)
    {
        value = TsValue.Void;
        done = false;
        if (_legacyValues == null)
            return false;

        if (Done || _legacyIndex >= _legacyValues.Count)
        {
            Done = true;
            done = true;
            return true;
        }

        value = _legacyValues.Get(_legacyIndex++);
        return true;
    }

    public override string ToString() => "[object Generator]";
}

// Runtime objects
// Detached, opaque identities and primitive indexes only. Never retain an image or context.
internal sealed record MathObjectHooks(object Image, object Context, int ValueOfTarget, int ToStringTarget);

public sealed class TsObject
{
    public string TypeName { get; }
    public Dictionary<string, TsValue> Fields { get; } = new();
    private int _generationId;
    private object? _declaredClass;
    private object? _declaredClassContext;

    internal void AttachDeclaredClass(object identity, object context)
    {
        _declaredClass = identity;
        _declaredClassContext = context;
    }

    internal bool IsDeclaredClass(object identity, object context) =>
        ReferenceEquals(_declaredClass, identity) && ReferenceEquals(_declaredClassContext, context);

    // Native URLSearchParams brand and list; null means an ordinary object.
    internal TypeSharp.VM.Interpreter.NativeUrlSearchParams.State? NativeUrlSearchParams { get; set; }

    // Nearest builtin Error ancestor of a script class ("Error", "TypeError", ...), set at
    // allocation from the linked class lineage; null for objects outside the Error family.
    internal string? ErrorBase { get; set; }
    // RT-87: set at allocation when the class or an ancestor has an accessor dispatched by name.
    internal bool HasClassAccessors;
    // RT-97: allocated by a script `new`. Host objects and the errors the runtime throws are not, even
    // when their type name is that of a script class, so typed calls on them are never redirected.
    internal bool IsScriptInstance;

    // String conversion of a URLSearchParams is its query string; of an Error, "Name: message".
    public override string ToString() => NativeUrlSearchParams is { } usp
        ? TypeSharp.VM.Interpreter.NativeUrlSearchParams.Serialize(usp)
        : TypeSharp.VM.Interpreter.ErrorMembers.IsErrorObject(this)
            ? TypeSharp.VM.Interpreter.ErrorMembers.Display(this)
            : base.ToString() ?? nameof(TsObject);

    internal object? TaggedAllocation { get; set; }
    internal object? TaggedRealm { get; set; }
    internal Uint8LengthOrigin? Uint8LengthOrigin { get; set; }
    internal Uint8SlotOrigin? Uint8SlotOrigin { get; set; }
    // A verified class carries only the extra context seal; its image
    // provenance remains in Uint8SlotOrigin. A literal carries both seals.
    internal object? StringAllocationContext { get; set; }
    internal object? StringLiteralImage { get; set; }
    internal MathObjectHooks? MathHooks { get; private set; }
    internal void AttachMathHooks(MathObjectHooks hooks)
    {
        if (MathHooks != null)
            throw new InvalidOperationException("Nominal Math hooks are assigned only at allocation");
        MathHooks = hooks;
    }
    // Native Date brand and timestamp, independent of script-visible Fields.
    // Null means unbranded; a present NaN is a branded invalid Date.
    internal double? NativeDateTimestamp { get; private set; }
    // Legacy "Date" allocations are ambiguous (including a user class with
    // that name). Only proven builtin construction admits the new setters.
    internal bool NativeDateMutationEligible { get; }

    internal void WriteNativeDateTimestamp(double timestamp)
    {
        if (!NativeDateMutationEligible || !NativeDateTimestamp.HasValue)
            throw new InvalidOperationException("Only a genuine Date has a timestamp slot");
        NativeDateTimestamp = timestamp;
    }
    // Only the native allocation path sets this retained backing and context.
    internal TsStringValue? NativeStringBacking { get; }
    internal object? NativeStringContext { get; }
    internal TsObject(TsStringValue backing, object context) : this("String")
    {
        NativeStringBacking = backing;
        NativeStringContext = context;
    }

    internal TsObject(double timestamp, bool mutationEligible) : this("Date")
    {
        NativeDateTimestamp = timestamp;
        NativeDateMutationEligible = mutationEligible;
    }

    public TsObject(string typeName, int generationId = 0)
    {
        TypeName = typeName;
        _generationId = generationId;
    }

    public TsValue GetField(string name) =>
        Fields.TryGetValue(name, out var val) ? val : TsValue.Void;

    public void SetField(string name, TsValue value) =>
        Fields[name] = value;

    // Set by any removal. Dictionary enumeration order equals insertion order
    // only while nothing was removed, so an untracked object that ever lost a
    // key is no longer enumerable in a reliable order.
    internal bool FieldOrderDirty { get; private set; }

    internal OrdinaryObjectKeyOrder? OrdinaryObjectKeys { get; private set; }

    internal void AttachOrdinaryObjectKeys(Interpreter.ExecutionContext context) =>
        OrdinaryObjectKeys = OrdinaryObjectKeyOrder.Create(context);

    internal void DeactivateOrdinaryObjectKeys(Interpreter.ExecutionContext context)
    {
        OrdinaryObjectKeyOrder? order = OrdinaryObjectKeys;
        OrdinaryObjectKeys = null;
        order?.Release(context);
    }

    internal void SetField(string name, TsValue value, Interpreter.ExecutionContext context)
    {
        if (OrdinaryObjectKeys is { } order && order.IsCurrent(context))
        {
            NativeObjectKeys.Debit(context, 1L + name.Length); // additional dictionary hash
            if (!Fields.ContainsKey(name)) order.Append(name, context);
        }
        Fields[name] = value;
    }

    internal bool RemoveField(string name, Interpreter.ExecutionContext context)
    {
        FieldOrderDirty = true;
        if (OrdinaryObjectKeys is { } order && order.IsCurrent(context))
        {
            NativeObjectKeys.Debit(context, 1L + name.Length); // additional dictionary hash
            if (Fields.ContainsKey(name)) order.Remove(name, context);
        }
        return Fields.Remove(name);
    }

}

public sealed partial class TsArray
{
    private TsValue[] _elements;
    private bool[]? _presence;
    private int _count;

    internal bool IsTemplateFrozen { get; }
    internal TsArrayValue? TemplateRaw { get; }

    private TsArray(TsValue[] dense, TsArrayValue? raw, TsHeap owner)
    {
        _elements = dense;
        _elementCharge = BufferCharge.Permanent(owner);
        _count = dense.Length;
        TemplateRaw = raw;
        IsTemplateFrozen = true;
    }

    // Ownership transfers: these exact-capacity stores never leave the builder.
    internal static TsArrayValue CreateFrozenTemplate(TsValue[] dense, TsHeap owner, TsArrayValue? raw = null) =>
        new(new TsArray(dense, raw, owner));

    internal void CheckTemplateWrite()
    {
        if (IsTemplateFrozen)
            throw Interpreter.Builtins.ArrayScriptError("TypeError", "Cannot modify a frozen template array");
    }


    public int Count => _count;
    public int Capacity => _elements.Length;

    public TsArray(int initialCapacity = 4)
    {
        _elements = Interpreter.EngineCeilings.NewArray<TsValue>(initialCapacity);
        _count = 0;
    }

    public TsValue Get(int index)
    {
        // JavaScript array reads outside the current length yield undefined;
        // this is also what makes destructuring defaults observable.
        if (index < 0 || index >= _count) return TsValue.Void;
        if (_presence != null && !_presence[index]) return TsValue.Void;
        return _elements[index];
    }

    public void Set(int index, TsValue value)
    {
        CheckTemplateWrite();
        if (index < 0) return;
        EnsureCapacity(index + 1L, needsPresence: index >= _count);
        if (index >= _count)
        {
            var presence = EnsurePresence();
            for (int i = _count; i < index; i++)
                presence[i] = false;
            presence[index] = true;
            _count = index + 1;
        }
        else
        {
            var presence = _presence;
            if (presence != null) presence[index] = true;
        }
        _elements[index] = value;
    }

    public void Add(TsValue value)
    {
        CheckTemplateWrite();
        EnsureCapacity(_count + 1L);
        if (_presence != null) _presence[_count] = true;
        _elements[_count++] = value;
    }

    public void RemoveLast()
    {
        CheckTemplateWrite();
        if (_count > 0) _count--;
    }

    public void RemoveAt(int index)
    {
        CheckTemplateWrite();
        if (index < 0 || index >= _count) return;
        Array.Copy(_elements, index + 1, _elements, index, _count - index - 1);
        if (_presence != null)
        {
            Array.Copy(_presence, index + 1, _presence, index, _count - index - 1);
            _presence[_count - 1] = false;
        }
        _count--;
    }

    public void Insert(int index, TsValue value)
    {
        CheckTemplateWrite();
        if (index < 0) index = 0;
        if (index > _count) index = _count;
        EnsureCapacity(_count + 1L);
        Array.Copy(_elements, index, _elements, index + 1, _count - index);
        _elements[index] = value;
        if (_presence != null)
        {
            Array.Copy(_presence, index, _presence, index + 1, _count - index);
            _presence[index] = true;
        }
        _count++;
    }

    public void DeleteAt(int index)
    {
        CheckTemplateWrite();
        if (index < 0 || index >= _count) return;
        var presence = EnsurePresence();
        _elements[index] = TsValue.Void;
        presence[index] = false;
    }

    // Extends the array when necessary and marks the target slot absent.
    // This is intentionally distinct from Set(index, TsValue.Void): a hole
    // is observable by array iteration methods even though reading it yields
    // undefined.
    public void SetHole(int index)
    {
        CheckTemplateWrite();
        if (index < 0) return;
        EnsureCapacity(index + 1L, needsPresence: true);
        var presence = EnsurePresence();

        if (index >= _count)
        {
            Array.Clear(presence, _count, index - _count);
            _count = index + 1;
        }

        _elements[index] = TsValue.Void;
        presence[index] = false;
    }

    public bool IsHole(int index)
    {
        if (index < 0 || index >= _count) return true;
        return _presence != null && !_presence[index];
    }

    public void Reverse()
    {
        if (_count > 1) CheckTemplateWrite();
        Array.Reverse(_elements, 0, _count);
        if (_presence != null) Array.Reverse(_presence, 0, _count);
    }

    private void EnsureCapacity(long required, bool needsPresence = false)
    {
        if (required > _elements.Length) Grow(required, needsPresence);
    }

    // RT-85: an array with a growth heap pays for its replacement buffers before they exist. Both are
    // allocated before either is published, so a refusal leaves the array as it was.
    private void Grow(long required, bool needsPresence)
    {
        if (required > Array.MaxLength)
            throw Interpreter.EngineCeilings.ArrayTooLong();

        var heap = _growthHeap;
        bool withPresence = _presence != null || needsPresence;
        bool afterSpread = _sizedBySpread;
        int capacity;
        long delta = 0;
        if (heap == null)
        {
            capacity = (int)Math.Min(Array.MaxLength, Math.Max(2L * _elements.Length, required));
        }
        else
        {
            long perSlot = ElementBytes + (withPresence ? 1 : 0);
            long held = (_elementCharge.IsCurrent(heap) ? ElementBytes * _elements.Length : 0) +
                (_presenceCharge.IsCurrent(heap) ? _presence?.LongLength ?? 0 : 0);
            capacity = PlanCapacity(_elements.Length, required, perSlot, held, heap.ArrayHeadroom, afterSpread);
            delta = checked(perSlot * capacity - held);
        }

        var elements = Interpreter.EngineCeilings.NewArray<TsValue>(capacity);
        Array.Copy(_elements, elements, _count);
        bool[]? presence = null;
        if (withPresence)
        {
            presence = Interpreter.EngineCeilings.NewArray<bool>(capacity);
            if (_presence != null) Array.Copy(_presence, presence, _count);
            else Array.Fill(presence, true, 0, _count);
        }

        _elements = elements;
        _presence = presence;
        _sizedBySpread = false;
        _elementCharge = heap == null ? default : new BufferCharge(heap);
        _presenceCharge = heap == null || presence == null ? default : new BufferCharge(heap);
        heap?.AccountArrayBuffers(delta);
    }

    /// <summary>
    /// The capacity a charged array grows to: double (an eighth more, and at least four slots, right after
    /// a spread sized it), or an eighth more when the quota cannot take that, and never less than
    /// <paramref name="required"/>. Only the bytes above <paramref name="held"/>,
    /// which the array has already paid for, have to fit in <paramref name="headroom"/>.
    /// </summary>
    internal static int PlanCapacity(int current, long required, long perSlot, long held, long headroom,
        bool afterSpread = false)
    {
        if (required > Array.MaxLength)
            throw Interpreter.EngineCeilings.ArrayTooLong();
        long affordable = headroom > long.MaxValue - held ? long.MaxValue : (headroom + held) / perSlot;
        long grown = afterSpread ? current + Math.Max(4L, current / 8) : 2L * current;
        long capacity = Math.Min(Array.MaxLength, Math.Max(grown, required));
        if (capacity > affordable)
            capacity = Math.Min(Array.MaxLength, Math.Max(current + Math.Max(1L, current / 8), required));
        if (capacity > affordable)
            throw new InvalidOperationException("Memory limit exceeded while growing an Array");
        return (int)capacity;
    }

    private bool[] EnsurePresence()
    {
        if (_presence == null)
        {
            var heap = _growthHeap;
            heap?.EnsureArrayAllocatable(_elements.Length);
            var presence = Interpreter.EngineCeilings.NewArray<bool>(_elements.Length);
            Array.Fill(presence, true, 0, _count);
            _presence = presence;
            if (heap != null)
            {
                _presenceCharge = new BufferCharge(heap);
                heap.AccountArrayBuffers(presence.Length);
            }
        }

        return _presence;
    }

    // An array literal fills its exact capacity from the last slot down. Its bitmap is part of the
    // literal's allocation and stays outside the ledger, as it always has.
    internal void SetLiteralSlot(int index, TsValue value)
    {
        _presence ??= new bool[_elements.Length];
        _elements[index] = value;
        _presence[index] = true;
        if (index >= _count) _count = index + 1;
    }
}

public sealed class TsMap
{
    private readonly List<KeyValuePair<TsValue, TsValue>> _entries = new();
    private readonly TsMapKeyComparer _comparer = TsMapKeyComparer.Instance;
    private ForEachCursor? _activeForEach;
    // Script own properties belong to the native map identity, not its entries.
    internal Dictionary<string, TsValue>? OwnProperties { get; private set; }

    internal void SetOwnProperty(string name, TsValue value) =>
        (OwnProperties ??= new(StringComparer.Ordinal))[name] = value;

    internal sealed class ForEachCursor(ForEachCursor? previous)
    {
        internal ForEachCursor? Previous { get; } = previous;
        internal int NextIndex { get; set; }
    }

    public int Count => _entries.Count;

    public IReadOnlyList<KeyValuePair<TsValue, TsValue>> Entries => _entries;

    public KeyValuePair<TsValue, TsValue> GetEntryAt(int index) => _entries[index];

    internal ForEachCursor BeginForEach()
    {
        var cursor = new ForEachCursor(_activeForEach);
        _activeForEach = cursor;
        return cursor;
    }

    internal bool TryReadForEachEntry(ForEachCursor cursor, out KeyValuePair<TsValue, TsValue> entry)
    {
        if (cursor.NextIndex >= _entries.Count)
        {
            entry = default;
            return false;
        }

        // Commit the unread boundary before invoking a callback that can mutate this map.
        entry = _entries[cursor.NextIndex++];
        return true;
    }

    internal void EndForEach(ForEachCursor cursor)
    {
        // Synchronous reentrant traversals unwind in LIFO order.
        System.Diagnostics.Debug.Assert(ReferenceEquals(_activeForEach, cursor));
        _activeForEach = cursor.Previous;
    }

    public TsValue Get(TsValue key)
    {
        var index = IndexOfKey(key);
        return index >= 0 ? _entries[index].Value : TsValue.Void;
    }

    public void Set(TsValue key, TsValue value)
    {
        if (key is TsFloat64Value float64 && BitConverter.DoubleToInt64Bits(float64.Value) == long.MinValue)
            key = TsValue.FromFloat64(0d);
        else if (key is TsFloat32Value float32 && BitConverter.SingleToInt32Bits(float32.Value) == int.MinValue)
            key = TsValue.FromFloat32(0f);

        var index = IndexOfKey(key);
        if (index >= 0)
        {
            _entries[index] = new KeyValuePair<TsValue, TsValue>(_entries[index].Key, value);
            return;
        }

        _entries.Add(new KeyValuePair<TsValue, TsValue>(key, value));
    }

    public bool Contains(TsValue key) => IndexOfKey(key) >= 0;

    public bool Remove(TsValue key)
    {
        var index = IndexOfKey(key);
        if (index < 0)
            return false;
        _entries.RemoveAt(index);
        for (var cursor = _activeForEach; cursor is not null; cursor = cursor.Previous)
        {
            if (index < cursor.NextIndex)
                cursor.NextIndex--;
        }
        return true;
    }

    public void Clear()
    {
        _entries.Clear();
        for (var cursor = _activeForEach; cursor is not null; cursor = cursor.Previous)
            cursor.NextIndex = 0;
    }

    private int IndexOfKey(TsValue key)
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            if (_comparer.Equals(_entries[i].Key, key))
                return i;
        }

        return -1;
    }
}

public sealed class TsSet
{
    private readonly List<TsValue> _entries = new();
    private readonly IEqualityComparer<TsValue> _comparer;

    // Public host Sets keep their historical comparator. Only native NewObject
    // chooses the Number/BigInt profile, for the lifetime of that instance.
    public TsSet() : this(false) { }

    internal TsSet(bool useInterpretedMembership) =>
        _comparer = useInterpretedMembership ? TsSetKeyComparer.Instance : TsValueMapKeyComparer.Instance;

    private ForEachCursor? _activeForEach;

    internal sealed class ForEachCursor(ForEachCursor? previous)
    {
        internal ForEachCursor? Previous { get; } = previous;
        internal int NextIndex;
    }

    public int Count => _entries.Count;

    public IReadOnlyList<TsValue> Entries => _entries;

    public TsValue GetAt(int index) => _entries[index];

    internal ForEachCursor BeginForEach()
    {
        var cursor = new ForEachCursor(_activeForEach);
        _activeForEach = cursor;
        return cursor;
    }

    internal bool TryReadForEachValue(ForEachCursor cursor, out TsValue value)
    {
        if (cursor.NextIndex >= _entries.Count)
        {
            value = TsValue.Void;
            return false;
        }

        // Advance before invoking a callback that can mutate this set.
        value = _entries[cursor.NextIndex++];
        return true;
    }

    internal void EndForEach(ForEachCursor cursor)
    {
        // Synchronous reentrant traversals unwind in LIFO order.
        System.Diagnostics.Debug.Assert(ReferenceEquals(_activeForEach, cursor));
        _activeForEach = cursor.Previous;
    }

    public bool Add(TsValue value)
    {
        if (Contains(value))
            return false;
        if (value is TsFloat64Value f64 && BitConverter.DoubleToInt64Bits(f64.Value) == long.MinValue)
            value = TsValue.FromFloat64(0d);
        else if (value is TsFloat32Value f32 && BitConverter.SingleToInt32Bits(f32.Value) == int.MinValue)
            value = TsValue.FromFloat32(0f);
        _entries.Add(value);
        return true;
    }

    public bool Contains(TsValue value) => IndexOf(value) >= 0;

    public bool Remove(TsValue value)
    {
        var index = IndexOf(value);
        if (index < 0)
            return false;
        _entries.RemoveAt(index);
        for (var cursor = _activeForEach; cursor is not null; cursor = cursor.Previous)
        {
            // Deletion at the boundary already shifts the next unread value into place.
            if (index < cursor.NextIndex)
                cursor.NextIndex--;
        }
        return true;
    }

    public void Clear()
    {
        _entries.Clear();
        for (var cursor = _activeForEach; cursor is not null; cursor = cursor.Previous)
            cursor.NextIndex = 0;
    }

    private int IndexOf(TsValue value)
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            if (_comparer.Equals(_entries[i], value))
                return i;
        }

        return -1;
    }
}

internal sealed class TsSetKeyComparer : IEqualityComparer<TsValue>
{
    internal static TsSetKeyComparer Instance { get; } = new();

    private enum Domain { Other, IntegerNumber, FloatingNumber, BigInt }

    private readonly record struct Key(Domain Kind, BigInteger Integer, double Float)
    {
        internal static Key Number(BigInteger value) => new(Domain.IntegerNumber, value, default);

        internal static Key Number(double value) =>
            double.IsFinite(value) && Math.Truncate(value) == value
                ? Number(new BigInteger(value))
                : new(Domain.FloatingNumber, default, value);
    }

    private static Key Classify(TsValue value) => value switch
    {
        TsInt32Value v => Key.Number(new BigInteger(v.Value)),
        TsInt64Value v => Key.Number(new BigInteger(v.Value)),
        TsUInt64Value v => new(Domain.BigInt, new BigInteger(v.Value), default),
        TsFloat32Value v => Key.Number((double)v.Value),
        TsFloat64Value v => Key.Number(v.Value),
        TsDecimalValue v => decimal.Truncate(v.Value) == v.Value ? Key.Number(new BigInteger(v.Value)) : Key.Number((double)v.Value),
        TsBigIntValue v => new(Domain.BigInt, v.Value, default),
        _ => default,
    };

    public bool Equals(TsValue? x, TsValue? y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x is null || y is null) return false;
        var a = Classify(x);
        var b = Classify(y);
        if (a.Kind != b.Kind) return false;
        return a.Kind switch
        {
            Domain.Other => TsValueMapKeyComparer.Instance.Equals(x, y),
            Domain.FloatingNumber => a.Float.Equals(b.Float), // Includes every NaN.
            _ => a.Integer == b.Integer,
        };
    }

    public int GetHashCode(TsValue value)
    {
        var key = Classify(value);
        return key.Kind switch
        {
            Domain.Other => TsValueMapKeyComparer.Instance.GetHashCode(value),
            Domain.FloatingNumber => HashCode.Combine(key.Kind, double.IsNaN(key.Float) ? double.NaN : key.Float),
            _ => HashCode.Combine(key.Kind, key.Integer),
        };
    }
}

// Map's Number keys compare exact integer payloads across input widths,
// without conflating rounded doubles with neighboring exact host ints.
// Public host Sets retain their historical comparer; scripting numeric types stay intact.
internal sealed class TsMapKeyComparer : IEqualityComparer<TsValue>
{
    internal static TsMapKeyComparer Instance { get; } = new();

    private enum Domain { Other, IntegerNumber, FloatingNumber, BigInt }

    private readonly record struct Key(Domain Kind, BigInteger Integer, double Floating)
    {
        internal static Key IntegerNumber(BigInteger value) => new(Domain.IntegerNumber, value, 0);

        internal static Key Number(double value) =>
            double.IsFinite(value) && Math.Truncate(value) == value
                ? IntegerNumber(new BigInteger(value))
                : new Key(Domain.FloatingNumber, default, value);
    }

    private static Key Normalize(TsValue value) => value switch
    {
        TsInt32Value v => Key.IntegerNumber(v.Value),
        TsInt64Value v => Key.IntegerNumber(v.Value),
        TsUInt64Value v => new Key(Domain.BigInt, v.Value, 0),
        TsFloat32Value v => Key.Number(v.Value),
        TsFloat64Value v => Key.Number(v.Value),
        TsDecimalValue v => decimal.Truncate(v.Value) == v.Value ? Key.IntegerNumber(new BigInteger(v.Value)) : Key.Number((double)v.Value),
        TsBigIntValue v => new Key(Domain.BigInt, v.Value, 0),
        _ => default,
    };

    public bool Equals(TsValue? x, TsValue? y)
    {
        if (ReferenceEquals(x, y))
            return true;
        if (x == null || y == null)
            return false;
        var a = Normalize(x);
        var b = Normalize(y);
        if (a.Kind != b.Kind)
            return false;

        return a.Kind switch
        {
            Domain.Other => TsValueMapKeyComparer.Instance.Equals(x, y),
            Domain.FloatingNumber => a.Floating.Equals(b.Floating), // Includes one NaN class.
            _ => a.Integer == b.Integer,
        };
    }

    public int GetHashCode(TsValue value)
    {
        var key = Normalize(value);
        return key.Kind switch
        {
            Domain.Other => TsValueMapKeyComparer.Instance.GetHashCode(value),
            Domain.FloatingNumber => HashCode.Combine(key.Kind,
                double.IsNaN(key.Floating) ? double.NaN : key.Floating),
            _ => HashCode.Combine(key.Kind, key.Integer),
        };
    }
}

internal sealed class TsValueMapKeyComparer : IEqualityComparer<TsValue>
{
    public static TsValueMapKeyComparer Instance { get; } = new();

    private TsValueMapKeyComparer()
    {
    }

    public bool Equals(TsValue? x, TsValue? y)
    {
        if (ReferenceEquals(x, y))
            return true;
        if (x == null || y == null)
            return false;
        if (x is TsNull or TsVoid || y is TsNull or TsVoid)
            return (x is TsNull && y is TsNull) || (x is TsVoid && y is TsVoid);
        if (x is TsStringValue xs && y is TsStringValue ys)
            return xs.Value == ys.Value;
        if (x is TsBoolValue xb && y is TsBoolValue yb)
            return xb.Value == yb.Value;
        if (IsNumber(x) && IsNumber(y))
            return SameValueZero(AsNumber(x), AsNumber(y));
        if (IsBigInt(x) && IsBigInt(y))
            return AsBigInt(x) == AsBigInt(y);
        if (x is TsObjectValue xo && y is TsObjectValue yo)
            return ReferenceEquals(xo.Value, yo.Value);
        if (x is TsFunctionValue { IsMethodValue: true } xm && y is TsFunctionValue { IsMethodValue: true } ym)
            return xm.FunctionName == ym.FunctionName;
        return false;
    }

    public int GetHashCode(TsValue obj)
    {
        if (obj is TsNull or TsVoid)
            return HashCode.Combine("null");
        if (obj is TsStringValue s)
            return HashCode.Combine("string", s.Value);
        if (obj is TsBoolValue b)
            return HashCode.Combine("boolean", b.Value);
        if (IsNumber(obj))
        {
            var value = AsNumber(obj);
            if (double.IsNaN(value))
                return HashCode.Combine("number", "NaN");
            if (value == 0)
                value = 0;
            return HashCode.Combine("number", value);
        }
        if (IsBigInt(obj))
            return HashCode.Combine("bigint", AsBigInt(obj));

        // Uint8Array identity is the wrapper, not live storage or a view snapshot.
        if (obj is TsUint8ArrayValue)
            return HashCode.Combine("ref", RuntimeHelpers.GetHashCode(obj));
        return HashCode.Combine("ref", RuntimeHelpers.GetHashCode(obj.RawValue ?? obj));
    }

    private static bool IsNumber(TsValue value) =>
        value is TsInt32Value or TsFloat32Value or TsFloat64Value or TsDecimalValue;

    private static bool IsBigInt(TsValue value) =>
        value is TsInt64Value or TsUInt64Value or TsBigIntValue;

    private static double AsNumber(TsValue value) => value switch
    {
        TsInt32Value v => v.Value,
        TsFloat32Value v => v.Value,
        TsFloat64Value v => v.Value,
        TsDecimalValue v => (double)v.Value,
        _ => double.NaN
    };

    private static BigInteger AsBigInt(TsValue value) => value switch
    {
        TsInt64Value v => v.Value,
        TsUInt64Value v => v.Value,
        TsBigIntValue v => v.Value,
        _ => BigInteger.Zero
    };

    private static bool SameValueZero(double left, double right) =>
        left == right || double.IsNaN(left) && double.IsNaN(right);
}

// Raised by the THROW opcode; carries the thrown script value so
// try/catch handlers can rebind it. Guard-rail exceptions (limits,
// verification) deliberately do NOT use this type and stay uncatchable.
public sealed class TsThrownException : InvalidOperationException
{
    public TsValue Value { get; }

    public TsThrownException(TsValue value)
        : base(DescribeThrown(value))
    {
        Value = value;
    }

    private static string DescribeThrown(TsValue value) => value switch
    {
        TsStringValue s => s.Value,
        TsObjectValue o when o.Value.GetField("message") is TsStringValue msg => msg.Value,
        TsUint8ArrayValue bytes => bytes.DiagnosticText(),
        _ => value.ToString() ?? "error"
    };
}

public readonly record struct TryHandler(int HandlerOffset, int StackDepth);

// Frame for VM execution
internal enum GeneratorPhase { Outside, Try, Catch, Finally }
internal enum GeneratorCompletionKind { Return, Throw, Jump }
internal readonly record struct GeneratorCompletion(GeneratorCompletionKind Kind, TsValue Value, int Target = 0, int Exits = 0);
internal sealed class GeneratorRegion(int enterOffset, int catchOffset, int finallyOffset, int baseline)
{
    internal int EnterOffset { get; } = enterOffset;
    internal int CatchOffset { get; } = catchOffset;
    internal int FinallyOffset { get; } = finallyOffset;
    internal int Baseline { get; } = baseline;
    internal GeneratorPhase Phase { get; set; } = GeneratorPhase.Try;
    internal GeneratorCompletion? Pending { get; set; }
}

public sealed class CallFrame
{
    internal bool IsTaggedGetterLookup { get; set; }
    // RT-76: run by its caller's ExecuteFrameCore activation instead of a nested C# call.
    internal bool IsInline;
    // RT-87: a setter frame entered by a store: its result is not pushed to the caller.
    internal bool DiscardResult;
    internal object? TypedDotGetterImage { get; set; }
    private const int InitialStackSlots = 256;
    private const int MaxStackSlots = 1_048_576;
    private TsValue[] _stack;

    // Separate from public arguments and the legacy class phantom slot.
    internal TsValue InvocationReceiver { get; init; } = TsValue.Void;

    public BytecodeFunction Function { get; }
    public TsValue[] Locals { get; }
    public TsValue[] Stack => _stack;
    public int StackPointer { get; set; }
    public int InstructionPointer;
    public CallFrame? Caller { get; set; }
    public Stack<TryHandler>? TryHandlers;
    internal Stack<GeneratorRegion>? GeneratorRegions;

    public CallFrame(BytecodeFunction function, CallFrame? caller = null)
    {
        Function = function;
        Locals = new TsValue[function.LocalCount + function.ParameterCount];
        int capacity = function.OperandStackCapacity > 0
            ? function.OperandStackCapacity
            : InitialStackSlots;
        _stack = new TsValue[capacity];
        StackPointer = 0;
        InstructionPointer = 0;
        Caller = caller;

        for (int i = 0; i < Locals.Length; i++)
            Locals[i] = TsValue.Void;
    }

    public void Push(TsValue value)
    {
        EnsureStackCapacity(StackPointer + 1);
        Stack[StackPointer++] = value;
    }

    public TsValue Pop()
    {
        if (StackPointer <= 0)
            throw new InvalidOperationException("Stack underflow");

        var value = Stack[--StackPointer];
        Stack[StackPointer] = TsValue.Void;
        return value;
    }

    public TsValue Peek() => StackPointer > 0 ? Stack[StackPointer - 1] : TsValue.Null;

    // The compiler-estimated stack depth is an initial allocation hint. Runtime
    // opcodes can still produce deeper transient stacks, so frames grow on
    // demand up to the VM guardrail instead of treating the estimate as a hard
    // execution limit.
    private void EnsureStackCapacity(int neededSlots)
    {
        if (neededSlots <= _stack.Length)
            return;

        if (neededSlots > MaxStackSlots)
            throw new InvalidOperationException($"Operand stack limit exceeded ({neededSlots} > {MaxStackSlots})");

        var newLength = _stack.Length;
        while (newLength < neededSlots)
        {
            newLength *= 2;
            if (newLength < 0 || newLength > MaxStackSlots)
            {
                newLength = MaxStackSlots;
                break;
            }
        }

        Array.Resize(ref _stack, newLength);
    }
}

// Heap for object allocation
public sealed class TsHeap
{
    private long _logicalBytes;
    // Template arrays can escape in host return values. Conservative permanent
    // charges survive context resets even after the executing image is collected.
    private long _templateBytes;
    private readonly long _maxBytes;
    private long _objectsCreated;
    private long _arraysCreated;
    private long _mapsCreated;
    private long _arrayChargeEpoch;

    internal long ArrayChargeEpoch => Interlocked.Read(ref _arrayChargeEpoch);
    internal void AccountArrayBuffers(long delta) => Interlocked.Add(ref _logicalBytes, delta);
    internal void AccountRangeArray(long bytes)
    {
        AccountArrayBuffers(bytes);
        Interlocked.Increment(ref _arraysCreated);
    }

    public long LogicalBytes => Interlocked.Read(ref _logicalBytes) + TemplateBytes;
    internal long TemplateBytes => Interlocked.Read(ref _templateBytes);
    internal void AccountTemplateBytes(long delta) => Interlocked.Add(ref _templateBytes, delta);
    public long ObjectsCreated => Interlocked.Read(ref _objectsCreated);
    public long ArraysCreated => Interlocked.Read(ref _arraysCreated);
    public long MapsCreated => Interlocked.Read(ref _mapsCreated);
    public long MaxBytes => LiveLimits is { } limits ? Math.Min(_maxBytes, limits.MaximumMemoryBytes) : _maxBytes;

    // The limits of the interpreter that owns this heap, so a quota set after it was built still counts.
    internal Interpreter.VMRuntimeLimits? LiveLimits { get; init; }

    public TsHeap(long maxBytes = long.MaxValue)
    {
        _maxBytes = maxBytes;
    }

    // Charge the retained metadata when a runtime value gets a String seal.
    internal void AccountTextEncoderBytes(long bytes) => Interlocked.Add(ref _logicalBytes, bytes);

    internal void AccountNativeBytes(long bytes) => Interlocked.Add(ref _logicalBytes, bytes);

    internal void AccountBigIntBytes(long bytes) => Interlocked.Add(ref _logicalBytes, bytes);

    internal void AccountStringMetadata(int bytes) => Interlocked.Add(ref _logicalBytes, bytes);

    internal void AccountJsonParsePayload(long bytes) => Interlocked.Add(ref _logicalBytes, bytes);
    internal void AccountObjectKeys(long bytes) => Interlocked.Add(ref _logicalBytes, bytes);

    public TsObject AllocateObject(string typeName)
    {
        Interlocked.Add(ref _logicalBytes, 128);
        Interlocked.Increment(ref _objectsCreated);
        return new TsObject(typeName);
    }

    internal TsObject AllocateNativeString(TsStringValue backing, object context)
    {
        Interlocked.Add(ref _logicalBytes, 128 + 64 + 2L * backing.Value.Length);
        Interlocked.Increment(ref _objectsCreated);
        return new TsObject(backing, context);
    }

    internal TsObject AllocateNativeDate(double timestamp, bool mutationEligible)
    {
        Interlocked.Add(ref _logicalBytes, 128);
        Interlocked.Increment(ref _objectsCreated);
        return new TsObject(timestamp, mutationEligible);
    }

    public TsObject AllocateObject(string typeName, int id)
    {
        Interlocked.Add(ref _logicalBytes, 128);
        Interlocked.Increment(ref _objectsCreated);
        return new TsObject(typeName, id);
    }

    public TsArray AllocateArray(int initialCapacity = 4)
    {
        long bytes = 64 + (long)initialCapacity * 8;
        EnsureArrayAllocatable(bytes);
        var array = new TsArray(initialCapacity, this);
        Interlocked.Add(ref _logicalBytes, bytes);
        Interlocked.Increment(ref _arraysCreated);
        return array;
    }

    internal TsArray AllocateNativeArray(int capacity)
    {
        long bytes = 64 + (long)capacity * 8;
        EnsureArrayAllocatable(bytes);
        var array = CreatePrepaidArray(capacity);
        Interlocked.Add(ref _logicalBytes, bytes);
        return array;
    }

    // For a caller that has already charged the array with the rest of one result.
    internal TsArray CreatePrepaidArray(int capacity)
    {
        var array = TsArray.CreateNative(this, capacity);
        Interlocked.Increment(ref _arraysCreated);
        return array;
    }

    private int _activeExecutions;

    internal void EnterExecution() => Interlocked.Increment(ref _activeExecutions);
    internal void LeaveExecution() => Interlocked.Decrement(ref _activeExecutions);

    // RT-85: the bytes an array may still take. Only running script is refused: the host may append to a
    // script array between calls, where the ledger belongs to a finished call and the next one resets it.
    internal long ArrayHeadroom => Volatile.Read(ref _activeExecutions) == 0 ? long.MaxValue : MaxBytes - LogicalBytes;

    internal void EnsureArrayAllocatable(long bytes)
    {
        if (bytes > ArrayHeadroom)
            throw new InvalidOperationException("Memory limit exceeded while allocating an Array");
    }

    public TsMap AllocateMap()
    {
        Interlocked.Add(ref _logicalBytes, 64);
        Interlocked.Increment(ref _mapsCreated);
        return new TsMap();
    }

    public TsSet AllocateSet() => AllocateSet(useInterpretedMembership: false);

    internal TsSet AllocateInterpretedSet() => AllocateSet(useInterpretedMembership: true);

    private TsSet AllocateSet(bool useInterpretedMembership)
    {
        Interlocked.Add(ref _logicalBytes, 64);
        Interlocked.Increment(ref _mapsCreated);
        return new TsSet(useInterpretedMembership);
    }

    public bool IsOverLimit() => LogicalBytes > MaxBytes;

    public void Reset()
    {
        Interlocked.Exchange(ref _logicalBytes, 0);
        Interlocked.Exchange(ref _objectsCreated, 0);
        Interlocked.Increment(ref _arrayChargeEpoch);
        Interlocked.Exchange(ref _arraysCreated, 0);
        Interlocked.Exchange(ref _mapsCreated, 0);
    }
}
