using System.Text;
using System.Text.RegularExpressions;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

internal static class NativeRegex
{
    internal const string TestName = "RegExp::test";
    internal const string InvokeMemberReference = "RegExp::<invoke-member-reference>";
    internal const string ReadTypedTestReference = "RegExp::<typed-test-reference>";
    private const string LastIndex = "lastIndex";
    private const string FlagOrder = "gimsuy";
    private const string Word = "A-Za-z0-9_";
    private const string Digit = "0-9";
    private const string Space = @"\u0009-\u000D\u0020\u00A0\u1680\u2000-\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF";
    private const string Line = @"\r\n\u2028\u2029";
    private static readonly TsFunctionValue TestReference = new(TestName);
    private static readonly TsFunctionValue ExecReference = new("RegExp::exec");
    private static readonly TsStringValue UndefinedInput = new("undefined");

    internal delegate TsValue InvokeOwnMethod(TsFunctionValue method, TsValue receiver);

    private enum Metadata
    {
        None, Source, Flags, Global, IgnoreCase, Multiline, DotAll, Unicode, Sticky, HasIndices, UnicodeSets,
    }

    private static Metadata MetadataProperty(TsRegexValue regex, string name)
    {
        var property = name switch
        {
            "source" => Metadata.Source,
            "flags" => Metadata.Flags,
            "global" => Metadata.Global,
            "ignoreCase" => Metadata.IgnoreCase,
            "multiline" => Metadata.Multiline,
            "dotAll" => Metadata.DotAll,
            "unicode" => Metadata.Unicode,
            "sticky" => Metadata.Sticky,
            "hasIndices" => Metadata.HasIndices,
            "unicodeSets" => Metadata.UnicodeSets,
            _ => Metadata.None,
        };
        return property != Metadata.None && RepresentedFlags(regex.Flags) ? property : Metadata.None;
    }

    internal static bool HasProperty(TsRegexValue regex, string name) =>
        name is LastIndex or "test" || (name == "exec" && RepresentedFlags(regex.Flags)) ||
        MetadataProperty(regex, name) != Metadata.None;

    internal static bool IsExecReference(TsValue? value) => ReferenceEquals(value, ExecReference);
    internal static bool IsIntrinsicReference(TsValue? value) => ReferenceEquals(value, TestReference) || IsExecReference(value);

    internal static TsValue ReadProperty(TsRegexValue regex, string name)
    {
        if (name == LastIndex)
            return regex.ScriptLastIndex;
        if (name == "test")
            return TestReference;
        if (name == "exec" && RepresentedFlags(regex.Flags))
            return ExecReference;
        return MetadataProperty(regex, name) switch
        {
            // Use the admitted carrier text, not the source file or the CLR matcher.
            Metadata.Source => TsValue.FromString(regex.Pattern),
            Metadata.Flags => TsValue.FromString(CanonicalFlags(regex.Flags)),
            Metadata.Global => TsValue.FromBool(regex.Flags.Contains('g')),
            Metadata.IgnoreCase => TsValue.FromBool(regex.Flags.Contains('i')),
            Metadata.Multiline => TsValue.FromBool(regex.Flags.Contains('m')),
            Metadata.DotAll => TsValue.FromBool(regex.Flags.Contains('s')),
            Metadata.Unicode => TsValue.FromBool(regex.Flags.Contains('u')),
            Metadata.Sticky => TsValue.FromBool(regex.Flags.Contains('y')),
            Metadata.HasIndices or Metadata.UnicodeSets => TsValue.FromBool(false),
            _ => TsValue.Void,
        };
    }

    internal static void WriteProperty(TsRegexValue regex, string name, TsValue value)
    {
        if (name == LastIndex)
            regex.ScriptLastIndex = value;
        else if (MetadataProperty(regex, name) != Metadata.None)
            throw Error($"Cannot assign to read only RegExp property '{name}'");
    }

    internal static bool DeleteProperty(TsRegexValue regex, string name)
    {
        if (name == LastIndex)
            throw Error("Cannot delete RegExp.lastIndex");
        // No own metadata slot to remove. This does not model a prototype.
        return MetadataProperty(regex, name) != Metadata.None;
    }

    internal static TsValue ReadTypedReference(TsValue receiver) =>
        receiver is TsRegexValue ? TestReference : receiver;

    internal static TsValue TestWithReceiver(TsValue? receiver, TsValue[] positional, InvokeOwnMethod invoke) =>
        receiver is TsRegexValue regex
            ? Test(regex, positional.Length > 0 ? positional[0] : TsValue.Void, invoke)
            : throw Error("Receiver is not a RegExp");

    // Keep the legacy contextless Builtins.TryGet compatibility; it cannot call
    // script callbacks without a real module, execution context and caller.
    internal static TsValue TestBuiltin(TsValue[] args, InvokeOwnMethod? invoke = null)
    {
        if (args.Length == 0 || args[0] is not TsRegexValue regex)
            throw new InvalidOperationException("RegExp.test requires a RegExp receiver and input");
        var input = args.Length > 1 ? args[1] : TsValue.Void;
        return invoke is null ? TestContextless(regex, input) : Test(regex, input, invoke);
    }

    internal static TsValue Test(TsRegexValue regex, TsValue inputValue, InvokeOwnMethod invoke)
    {
        // Input may mutate lastIndex. Read the carrier only after converting the input;
        // throwing during either conversion must not introduce a cursor write.
        var input = StringText(inputValue, invoke);
        var start = ScriptCursor(regex, invoke);
        bool sticky = regex.Flags.Contains('y');
        var matcher = regex.ScriptMatcher;
        if (!sticky && !regex.Flags.Contains('g'))
            return TsValue.FromBool(matcher.IsMatch(input));
        return MatchAtCursor(regex, matcher, input, start, sticky);
    }

    internal static TsValue Exec(TsValue? receiver, TsValue inputValue, ExecutionContext context)
    {
        if (receiver is not TsRegexValue regex || !RepresentedFlags(regex.Flags))
            throw Error("RegExp.exec requires a native RegExp with supported flags");
        var subject = inputValue switch
        {
            TsStringValue text => text,
            TsVoid => UndefinedInput,
            _ => throw Error("RegExp.exec input must be a string or undefined"),
        };

        long reserved = 0;
        try
        {
            bool sticky = regex.Flags.Contains('y');
            bool stateful = sticky || regex.Flags.Contains('g');
            double start = 0;
            DebitExec(context, 1);
            if (stateful)
            {
                var cursor = regex.ScriptLastIndex;
                if (!IsPrimitive(cursor))
                    throw Error("RegExp.exec lastIndex must be a scalar");
                if (cursor is TsStringValue cursorText)
                {
                    // Existing span parsing may scan more than once and use
                    // bounded radix BigInteger scratch before overflow.
                    DebitExec(context, checked(4L * cursorText.Value.Length));
                    Reserve(checked(1024 + 4L * cursorText.Value.Length));
                }
                start = ScriptCursor(regex, null);
                context.CheckCancellation();
            }

            // This is a conservative allowance, not the CLR's allocation
            // formula. Account for constant expansion of the existing lowering
            // and simultaneous builder, parser, compiled representation and group metadata.
            long patternUnits = regex.Pattern.Length;
            DebitExec(context, checked(16 + 128 * patternUnits));
            Reserve(checked(256 + 4096 * patternUnits));
            var matcher = CreateScriptMatcher(regex);
            context.CheckCancellation();
            var numbers = matcher.GetGroupNumbers();
            context.CheckCancellation();
            var names = matcher.GetGroupNames();
            context.CheckCancellation();
            if (numbers.Length == 0 || names.Length != numbers.Length)
                throw Error("RegExp.exec only supports unnamed positional captures");
            for (int i = 0; i < numbers.Length; i++)
            {
                DebitExec(context, checked(1L + names[i].Length));
                if (numbers[i] != i ||
                    !int.TryParse(names[i], System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out int number) || number != i)
                    throw Error("RegExp.exec only supports unnamed positional captures");
            }

            const long cursorBytes = 32;
            TsValue Miss()
            {
                if (!stateful) return TsValue.Null;
                Reserve(cursorBytes);
                var reset = TsValue.FromFloat64(0);
                context.CheckCancellation();
                Release(cursorBytes);
                context.Heap.AccountArrayBuffers(cursorBytes);
                regex.ScriptLastIndex = reset;
                return TsValue.Null;
            }
            // Admission, including named-capture rejection, precedes even an
            // oversized g/y reset. Bound the double before narrowing to int.
            string input = subject.Value;
            if (start > input.Length) return Miss();

            int count = TsArray.CheckRangeLength(numbers.Length);
            // Charge before entering CLR; the existing 100 ms Match timeout is
            // cooperative. VM cancellation cannot interrupt this CLR call.
            DebitExec(context, checked(1L + input.Length + patternUnits + count));
            Reserve(checked(256 + 192L * count + 32L * input.Length + 64 * patternUnits));
            var match = matcher.Match(input, (int)start);
            context.CheckCancellation();
            if (!match.Success || (sticky && match.Index != (int)start)) return Miss();

            // Array wrapper, owner, storage header, dense slots and index wrapper.
            // The retained subject wrapper is aliased, not cloned or charged twice.
            long retained = checked(192 + 8L * count + (stateful ? cursorBytes : 0));
            var groups = match.Groups;
            for (int i = 0; i < count; i++)
            {
                var group = groups[i];
                DebitExec(context, 1);
                if (group.Success)
                {
                    DebitExec(context, group.ValueSpan.Length);
                    retained = checked(retained + 64 + 2L * group.ValueSpan.Length);
                }
            }
            DebitExec(context, 2L * count);
            Reserve(retained);
            var elements = new TsValue[count];
            for (int i = 0; i < count; i++)
            {
                context.CheckCancellation();
                var group = groups[i];
                elements[i] = group.Success ? TsValue.FromString(group.ValueSpan.ToString()) : TsValue.Void;
            }
            var result = TsArray.CreateOwnedRegexMatch(elements, context.Heap, TsValue.FromInt32(match.Index), subject);
            var end = stateful ? TsValue.FromFloat64(match.Index + match.Length) : null;
            context.CheckCancellation();
            Release(retained);
            context.Heap.AccountRangeArray(retained);
            if (end != null) regex.ScriptLastIndex = end;
            return result;
        }
        finally
        {
            Release(reserved);
        }

        void Release(long bytes)
        {
            context.PendingNativeStringBytes -= bytes;
            reserved -= bytes;
        }

        void Reserve(long extra)
        {
            context.CheckCancellation();
            long live = context.Heap.LogicalBytes;
            long limit = Math.Min(context.Heap.MaxBytes, context.Limits.MaximumMemoryBytes);
            long strings = context.PendingNativeStringBytes;
            long bigInts = context.PendingBigIntBytes;
            long bytes = context.PendingUint8ArrayBytes;
            if (live < 0 || strings < 0 || bigInts < 0 || bytes < 0 || extra < 0 || live > limit ||
                strings > limit - live || bigInts > limit - live - strings ||
                bytes > limit - live - strings - bigInts || extra > limit - live - strings - bigInts - bytes)
                throw new InvalidOperationException("Memory limit exceeded while processing RegExp.exec");
            reserved = checked(reserved + extra);
            context.PendingNativeStringBytes = checked(strings + extra);
        }
    }

    private static void DebitExec(ExecutionContext context, long work)
    {
        context.CheckCancellation();
        long used = context.InstructionCount;
        long limit = context.Limits.MaximumInstructions;
        if (used < 0 || work < 0 || used > limit || work > limit - used)
            throw new InvalidOperationException("Execution limit exceeded while processing RegExp.exec");
        context.InstructionCount = checked(used + work);
    }

    internal static double ScriptCursor(TsRegexValue regex, InvokeOwnMethod? invoke)
    {
        var cursor = invoke == null ? regex.ScriptLastIndex : Primitive(regex.ScriptLastIndex, stringHint: false, invoke);
        if (cursor is TsBigIntValue)
            throw Error("Cannot convert a BigInt value to a number");
        var number = CursorNumber(cursor);
        return number > 0 ? Math.Min(Math.Truncate(number), 9007199254740991d) : 0d;
    }

    private static TsValue TestContextless(TsRegexValue regex, TsValue inputValue)
    {
        var input = Builtins.S(inputValue);
        bool sticky = regex.Flags.Contains('y');
        if (!sticky && !regex.Flags.Contains('g'))
            return TsValue.FromBool(regex.Test(input));
        var number = CursorNumber(regex.ScriptLastIndex);
        return MatchAtCursor(regex, regex.Regex, input, number > 0 ? Math.Truncate(number) : 0, sticky);
    }

    private static TsValue MatchAtCursor(TsRegexValue regex, Regex matcher, string input, double start, bool sticky)
    {
        // Do not narrow to an integer before checking the UTF-16 input bound.
        if (start <= input.Length)
        {
            var match = matcher.Match(input, (int)start);
            if (match.Success && (!sticky || match.Index == (int)start))
            {
                regex.ScriptLastIndex = TsValue.FromFloat64(match.Index + match.Length);
                return TsValue.FromBool(true);
            }
        }
        regex.ScriptLastIndex = TsValue.FromFloat64(0);
        return TsValue.FromBool(false);
    }

    private static double CursorNumber(TsValue value) => value switch
    {
        TsInt32Value v => v.Value,
        TsInt64Value v => v.Value,
        TsUInt64Value v => v.Value,
        TsFloat32Value v => v.Value,
        TsFloat64Value v => v.Value,
        TsDecimalValue v => (double)v.Value,
        TsStringValue v => EcmaNumberText.Parse(v.Value),
        TsBoolValue v => v.Value ? 1 : 0,
        TsNull => 0,
        _ => double.NaN,
    };

    internal static string PropertyKey(TsValue value, InvokeOwnMethod invoke) =>
        value is TsStringValue text ? text.Value : StringText(value, invoke);

    private static string StringText(TsValue value, InvokeOwnMethod invoke) =>
        DefaultText(Primitive(value, stringHint: true, invoke));

    // Only the RegExp surface opts in. In particular, recursion through the
    // existing ArrayText helper does not canonicalize contained Regex wrappers.
    private static string DefaultText(TsValue value) =>
        value is TsRegexValue regex ? ScriptText(regex) : NativeString.RegExpDefaultText(value);

    private static bool IsPrimitive(TsValue v) => v is TsVoid or TsNull or TsBoolValue or
        TsInt32Value or TsInt64Value or TsUInt64Value or TsBigIntValue or TsFloat32Value or
        TsFloat64Value or TsDecimalValue or TsStringValue;

    private static TsValue Primitive(TsValue value, bool stringHint, InvokeOwnMethod invoke)
    {
        if (IsPrimitive(value))
            return value;
        if (value is TsObjectValue { Value.TypeName: "Object" } ordinary)
        {
            var first = stringHint ? "toString" : "valueOf";
            var second = stringHint ? "valueOf" : "toString";
            var result = TryOrdinaryMethod(first) ?? TryOrdinaryMethod(second);
            return result ?? throw Error("Cannot convert object to primitive value");

            TsValue? TryOrdinaryMethod(string name)
            {
                // Presence, not the carrier, decides whether the default is visible.
                if (!ordinary.Value.Fields.TryGetValue(name, out var slot))
                    return name == "toString" ? TsValue.FromString(DefaultText(ordinary)) : null;
                if (slot is not TsFunctionValue function)
                    return null;
                var converted = invoke(function, ordinary);
                return IsPrimitive(converted) ? converted : null;
            }
        }
        if (!stringHint && value is TsObjectValue date && NativeDate.TryGetTimestamp(date, out var timestamp))
            return TsValue.FromFloat64(timestamp);
        return TsValue.FromString(DefaultText(value));
    }

    internal static bool RepresentedFlags(string flags)
    {
        int seen = 0;
        foreach (var flag in flags)
        {
            int bit = FlagOrder.IndexOf(flag);
            if (bit < 0 || (seen & (1 << bit)) != 0)
                return false;
            seen |= 1 << bit;
        }
        return true;
    }

    private static string CanonicalFlags(string flags) => new(FlagOrder.Where(flags.Contains).ToArray());

    internal static string ScriptText(TsRegexValue regex)
    {
        if (!RepresentedFlags(regex.Flags))
            return regex.ToString();
        return $"/{regex.Pattern}/{CanonicalFlags(regex.Flags)}";
    }

    internal static Regex CreateScriptMatcher(TsRegexValue regex)
    {
        if (!RepresentedFlags(regex.Flags) || !TryLowerPattern(regex.Pattern, regex.Flags, out var lowered)
            || lowered == regex.Pattern)
            return regex.Regex;
        return new Regex(lowered, regex.Regex.Options, regex.Regex.MatchTimeout);
    }

    private static string Predicate(string set, bool inverse = false) =>
        "(?-i:[" + (inverse ? "^" : "") + set + "])";

    // Not a regex grammar. If an unfamiliar construct, in-class inverse form,
    // or range-dependent shorthand could require semantic reconstruction, retain
    // the entire original matcher rather than applying a misleading partial rewrite.
    private static bool TryLowerPattern(string pattern, string flags, out string lowered)
    {
        lowered = pattern;
        bool inClass = false;
        bool multiline = flags.Contains('m');
        bool dotAll = flags.Contains('s');
        bool ignoreCase = flags.Contains('i');
        var result = new StringBuilder(pattern.Length);
        for (int i = 0; i < pattern.Length; ++i)
        {
            char token = pattern[i];
            if (token == '\\')
            {
                int start = i;
                if (++i == pattern.Length)
                    return false;
                char escape = pattern[i];
                string? set = char.ToLowerInvariant(escape) switch
                {
                    'd' => Digit,
                    's' => Space,
                    'w' => Word,
                    _ => null,
                };
                if (set is not null)
                {
                    bool inverse = char.IsUpper(escape);
                    if (!inClass)
                        result.Append(Predicate(set, inverse));
                    else
                    {
                        if (inverse || (ignoreCase && set == Word) ||
                            (start > 0 && pattern[start - 1] == '-') ||
                            (i + 1 < pattern.Length && pattern[i + 1] == '-'))
                            return false;
                        result.Append(set);
                    }
                    continue;
                }
                if (!inClass && escape is 'b' or 'B')
                {
                    string word = Predicate(Word);
                    result.Append(escape == 'b'
                        ? $"(?:(?<!{word})(?={word})|(?<={word})(?!{word}))"
                        : $"(?:(?<={word})(?={word})|(?<!{word})(?!{word}))");
                    continue;
                }
                if (char.IsAsciiDigit(escape))
                {
                    while (i + 1 < pattern.Length && char.IsAsciiDigit(pattern[i + 1]))
                        ++i;
                }
                else if (escape is 'x' or 'u' or 'c')
                {
                    int count = escape == 'x' ? 2 : escape == 'u' ? 4 : 1;
                    if (i + count >= pattern.Length)
                        return false;
                    i += count;
                }
                else if (char.IsAsciiLetter(escape) && escape is not ('b' or 'f' or 'n' or 'r' or 't' or 'v'))
                {
                    // E.g. named backrefs, property escapes and .NET-only anchors.
                    return false;
                }
                result.Append(pattern, start, i - start + 1);
                continue;
            }
            if (token == '[')
            {
                if (inClass)
                    return false;
                inClass = true;
            }
            else if (token == ']' && inClass)
                inClass = false;
            else if (!inClass)
            {
                if (token == '(' && i + 1 < pattern.Length && pattern[i + 1] == '?' &&
                    (i + 2 == pattern.Length || pattern[i + 2] is not (':' or '=' or '!')))
                    return false;
                if (token == '^')
                {
                    result.Append(multiline ? @"(?:\A|(?<=[" + Line + "]))" : @"\A");
                    continue;
                }
                if (token == '$')
                {
                    result.Append(multiline ? @"(?:\z|(?=[" + Line + "]))" : @"\z");
                    continue;
                }
                if (token == '.' && !dotAll)
                {
                    result.Append("[^").Append(Line).Append(']');
                    continue;
                }
            }
            result.Append(token);
        }
        if (inClass)
            return false;
        lowered = result.ToString();
        return true;
    }

    private static TsThrownException Error(string message)
    {
        var error = new TsObject("TypeError");
        error.SetField("name", TsValue.FromString("TypeError"));
        error.SetField("message", TsValue.FromString(message));
        return new TsThrownException(TsValue.FromObject(error));
    }
}
