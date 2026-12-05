using System.Text;
using System.Text.RegularExpressions;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

internal static partial class NativeString
{
    internal readonly record struct RegexCallback(bool WithReceiver, Func<TsValue[], TsValue> Invoke);

    // Called only after the existing String receiver check; the only new
    // operand brand here is the actual RegExp carrier.
    private static TsValue ReplaceRegex(string text, TsRegexValue regex, TsValue replacement,
        Conversion? conversion, RegexCallback? callback, NativeRegex.InvokeOwnMethod? cursorHook)
    {
        string? template = callback == null ? RegexOperandText(replacement, conversion) : null;
        conversion?.Reserve(0);
        bool global = regex.Flags.Contains('g'), sticky = regex.Flags.Contains('y'), unicode = regex.Flags.Contains('u');
        if (global) SetCursor(regex, 0);

        Regex? matcher = null;
        RegexCaptures? captures = null;
        RegexTextOutput? output = null;
        int consumed = 0;
        List<Match>? snapshot = null;
        // Account each independent matcher result before the attempt. Only the
        // callback path keeps earlier accepted results live across attempts.
        long matchBytes = 0;
        long listBytes = 0;
        bool matched = false;
        while (true)
        {
            // An ordinary nonsticky, nonglobal replace still reads and
            // coerces lastIndex, but never uses or writes the resulting index.
            var cursor = NativeRegex.ScriptCursor(regex, cursorHook);
            conversion?.Reserve(0);
            double selected = global || sticky ? cursor : 0;
            Match? match = null;
            if (selected <= text.Length)
            {
                int start = (int)selected;
                if (sticky && unicode && BetweenPair(text, start))
                    --start;
                if (matcher == null)
                {
                    matcher = RegexMatcher(regex, conversion);
                    captures = new RegexCaptures(matcher, conversion);
                    matchBytes = captures.MatchBytes;
                }
                conversion?.Reserve(matchBytes);
                match = RegexMatch(matcher, text, start, conversion);
                // The existing matcher can consume half a pair for grammars
                // outside our Unicode scope. Do not rewind a global scan.
                if (!match.Success || match.Index < consumed || sticky && match.Index != start)
                {
                    match = null;
                    conversion?.Release(matchBytes);
                }
            }

            if (match == null)
            {
                if (global || sticky) SetCursor(regex, 0);
                break;
            }

            matched = true;
            int end = match.Index + match.Length;
            if (global || sticky) SetCursor(regex, end);
            if (global && match.Length == 0)
            {
                int next = AdvanceRegexIndex(text, end, unicode);
                conversion?.Charge(next - end);
                SetCursor(regex, next);
            }

            if (callback != null)
            {
                if (snapshot == null)
                {
                    conversion?.Reserve(64);
                    snapshot = new List<Match>();
                }
                if (snapshot.Count == snapshot.Capacity)
                {
                    int grown = GrowRegexVector(snapshot.Capacity);
                    long nextBytes = 64 + IntPtr.Size * (long)grown;
                    conversion?.Reserve(nextBytes);
                    snapshot.Capacity = grown;
                    conversion?.Release(listBytes);
                    listBytes = nextBytes;
                }
                snapshot.Add(match);
            }
            else
            {
                output ??= new RegexTextOutput(conversion);
                output.Append(text.AsSpan(consumed, match.Index - consumed));
                AppendRegexTemplate(output, template!, text, match, captures!, conversion);
                conversion?.Release(matchBytes);
            }
            consumed = end;
            if (!global) break;
        }

        if (!matched) return TsValue.FromString(text);
        if (callback is { } call)
        {
            output = new RegexTextOutput(conversion);
            consumed = 0;
            foreach (Match match in snapshot!)
            {
                output.Append(text.AsSpan(consumed, match.Index - consumed));
                var (args, vectorBytes) = captures!.Arguments(match, text, call.WithReceiver, conversion);
                var value = call.Invoke(args);
                conversion?.Reserve(0);
                output.Append(RegexOperandText(value, conversion).AsSpan());
                // The positional vector itself cannot escape the managed
                // frame; its values can, and remain covered by this operation.
                conversion?.Release(vectorBytes);
                consumed = match.Index + match.Length;
            }
        }
        output!.Append(text.AsSpan(consumed));
        return TsValue.FromString(output.Finish());
    }

    private static TsValue SplitRegex(string text, TsRegexValue separator, uint limit, Conversion? conversion)
    {
        conversion?.Reserve(128);
        var result = new TsArray(0);
        if (limit == 0) return new TsArrayValue(result);

        var matcher = RegexMatcher(separator, conversion);
        var captures = new RegexCaptures(matcher, conversion);
        bool unicode = separator.Flags.Contains('u');
        long backing = 0;
        if (text.Length == 0)
        {
            conversion?.Reserve(captures.MatchBytes);
            if (!RegexMatch(matcher, text, 0, conversion).Success) EmitString(text.AsSpan());
            conversion?.Release(captures.MatchBytes);
            return new TsArrayValue(result);
        }

        int previous = 0, q = 0;
        while (q < text.Length)
        {
            conversion?.Reserve(captures.MatchBytes);
            var match = RegexMatch(matcher, text, q, conversion);
            if (!match.Success || match.Index == text.Length)
            {
                conversion?.Release(captures.MatchBytes);
                break;
            }

            // Match(input, q) finds the first forward match without slicing
            // input. Skip failed positions, but not to a low surrogate in u.
            int candidate = match.Index;
            if (unicode && BetweenPair(text, candidate))
            {
                q = candidate + 1;
                conversion?.Charge(1);
                conversion?.Release(captures.MatchBytes);
                continue;
            }

            int end = candidate + match.Length;
            if (end == previous)
            {
                q = AdvanceRegexIndex(text, candidate, unicode);
                conversion?.Charge(q - candidate);
                conversion?.Release(captures.MatchBytes);
                continue;
            }

            EmitString(text.AsSpan(previous, candidate - previous));
            for (int i = 1; i <= captures.Count && (uint)result.Count < limit; ++i)
            {
                var group = captures.Get(match, i);
                if (group.Success) EmitString(group.ValueSpan);
                else Emit(TsValue.Void);
            }
            conversion?.Release(captures.MatchBytes);
            if ((uint)result.Count == limit) return new TsArrayValue(result);
            previous = q = end;
            // Same monotonic boundary policy for an unsupported matcher shape
            // that consumed just the high unit of a valid pair.
            if (unicode && BetweenPair(text, q))
            {
                ++q;
                conversion?.Charge(1);
            }
        }
        EmitString(text.AsSpan(previous));
        return new TsArrayValue(result);

        void EmitString(ReadOnlySpan<char> value)
        {
            conversion?.Output(value.Length);
            Emit(TsValue.FromString(value.ToString()));
        }

        void Emit(TsValue value)
        {
            conversion?.Charge(1);
            int old = result.Capacity;
            bool grow = result.Count == old;
            long bytes = grow ? 64 + IntPtr.Size * (long)(old == 0 ? 1 : GrowRegexVector(old)) : 0;
            if (grow) conversion?.Reserve(bytes);
            result.Add(value);
            if (grow)
            {
                conversion?.Release(backing);
                backing = bytes;
            }
        }
    }

    private static string RegexOperandText(TsValue value, Conversion? conversion)
    {
        if (conversion != null)
        {
            if (conversion.IsLiteral(value)) return conversion.ToText(value, admittedPair: true);
            // Keep legacy hook-free rendering. Some carriers have input-sized
            // text even on that path, so account the fallback before it runs.
            long units = value switch
            {
                TsUint8ArrayValue bytes => 4L * bytes.Length,
                TsRegexValue regex => 2L + regex.Pattern.Length + regex.Flags.Length,
                TsFunctionValue function => 11L + function.FunctionName.Length,
                _ => 64,
            };
            if (units > RawTextCeiling) throw Error("RangeError", "Invalid string length");
            conversion.Charge(1 + units);
            conversion.Reserve(128 + 4 * units);
        }
        return IsLiteralPrimitive(value) ? Text(value) : Builtins.S(value);
    }

    private static int GrowRegexVector(int capacity) =>
        capacity == 0 ? 4 : checked(capacity * 2);

    private static bool BetweenPair(string text, int index) =>
        index > 0 && index < text.Length && char.IsLowSurrogate(text[index]) && char.IsHighSurrogate(text[index - 1]);

    private static int AdvanceRegexIndex(string text, int index, bool unicode) =>
        checked(index + (unicode && index < text.Length && BetweenPair(text, index + 1) ? 2 : 1));

    private static void SetCursor(TsRegexValue regex, int index) => regex.ScriptLastIndex = TsValue.FromFloat64(index);

    private static Regex RegexMatcher(TsRegexValue regex, Conversion? conversion)
    {
        conversion?.Charge(1L + regex.Pattern.Length);
        conversion?.Reserve(128 + 32L * regex.Pattern.Length);
        return regex.ScriptMatcher;
    }

    private static Match RegexMatch(Regex matcher, string text, int start, Conversion? conversion)
    {
        ExecutionContext.Running?.CheckCancellation(); // between matches; one match is bounded by its own timeout
        conversion?.Charge(1);
        var match = matcher.Match(text, start);
        conversion?.CheckCancellation();
        conversion?.Charge(match.Success ? (long)match.Index + match.Length - start : (long)text.Length - start);
        return match;
    }

    private sealed class RegexTextOutput
    {
        private readonly Conversion? _conversion;
        private readonly StringBuilder _text;
        private long _bufferBytes;

        internal RegexTextOutput(Conversion? conversion)
        {
            _conversion = conversion;
            _bufferBytes = 96;
            _conversion?.Reserve(_bufferBytes);
            _text = new StringBuilder(16);
        }

        internal void Append(ReadOnlySpan<char> value)
        {
            _conversion?.Charge(value.Length);
            var (_, capacity) = RawTextSize(_text.Length, _text.Capacity, value.Length);
            if (capacity != _text.Capacity)
            {
                long bytes = 64 + 2L * capacity;
                _conversion?.Reserve(bytes);
                _text.EnsureCapacity(capacity);
                _conversion?.Release(_bufferBytes);
                _bufferBytes = bytes;
            }
            _text.Append(value);
        }

        internal string Finish()
        {
            _conversion?.Output(_text.Length);
            return _text.ToString();
        }
    }

    private sealed class RegexCaptures
    {
        private readonly int[] _numbers;
        private readonly string[] _names;
        internal int Count => _numbers.Length - 1;
        internal bool HasNames { get; }
        internal long MatchBytes => 256 + 192L * _numbers.Length;

        internal RegexCaptures(Regex matcher, Conversion? conversion)
        {
            // The caller reserves by pattern size before metadata allocations;
            // each distinct group takes at least one source token.
            _numbers = matcher.GetGroupNumbers();
            _names = matcher.GetGroupNames();
            for (int i = 1; i < _names.Length; ++i)
            {
                conversion?.Charge(1 + _names[i].Length);
                if (!char.IsAsciiDigit(_names[i][0])) HasNames = true;
            }
        }

        internal Group Get(Match match, int position) => match.Groups[_numbers[position]];

        internal int NamePosition(ReadOnlySpan<char> name, Conversion? conversion)
        {
            for (int i = 1; i < _names.Length; ++i)
            {
                conversion?.Charge(1 + _names[i].Length);
                if (!char.IsAsciiDigit(_names[i][0]) && name.SequenceEqual(_names[i])) return i;
            }
            return 0;
        }

        internal (TsValue[] Values, long Bytes) Arguments(Match match, string text, bool withReceiver, Conversion? conversion)
        {
            int length = checked(Count + 3 + (HasNames ? 1 : 0) + (withReceiver ? 1 : 0));
            long bytes = 64 + IntPtr.Size * (long)length;
            conversion?.Charge(length);
            conversion?.Reserve(bytes + 128);
            var args = new TsValue[length];
            int offset = 0;
            if (withReceiver) args[offset++] = TsValue.Void;
            args[offset++] = GroupValue(match);
            TsObject? named = null;
            if (HasNames)
            {
                conversion?.Reserve(256 + 192L * Count);
                named = new TsObject("Object");
            }
            for (int i = 1; i <= Count; ++i)
            {
                var value = GroupValue(Get(match, i));
                args[offset++] = value;
                if (named != null && !char.IsAsciiDigit(_names[i][0])) named.SetField(_names[i], value);
            }
            args[offset++] = TsValue.FromInt32(match.Index);
            args[offset++] = TsValue.FromString(text);
            if (named != null) args[offset] = TsValue.FromObject(named);
            return (args, bytes);

            TsValue GroupValue(Group group)
            {
                if (!group.Success) return TsValue.Void;
                conversion?.Output(group.Length);
                return TsValue.FromString(group.Value);
            }
        }
    }

    private static void AppendRegexTemplate(RegexTextOutput output, string template, string text, Match match,
        RegexCaptures captures, Conversion? conversion)
    {
        conversion?.Charge(template.Length);
        int literalStart = 0;
        bool namedTokens = captures.HasNames;
        int end = match.Index + match.Length;
        for (int i = 0; i < template.Length - 1; ++i)
        {
            if (template[i] != '$') continue;
            int last = i + 1;
            char token = template[last];
            ReadOnlySpan<char> insert;
            switch (token)
            {
                case '$': insert = "$"; break;
                case '&': insert = match.ValueSpan; break;
                case '`': insert = text.AsSpan(0, match.Index); break;
                case '\'': insert = text.AsSpan(end); break;
                case '<' when namedTokens:
                    int close = template.IndexOf('>', last + 1);
                    if (close < 0)
                    {
                        // No later $< can have a closing delimiter either;
                        // continue recognizing the other replacement tokens.
                        namedTokens = false;
                        continue;
                    }
                    int position = captures.NamePosition(template.AsSpan(last + 1, close - last - 1), conversion);
                    insert = position == 0 ? default : captures.Get(match, position).ValueSpan;
                    last = close;
                    break;
                case >= '0' and <= '9':
                    int number = token - '0';
                    if (last + 1 < template.Length && char.IsAsciiDigit(template[last + 1]))
                    {
                        int two = 10 * number + template[last + 1] - '0';
                        if (two > 0 && two <= captures.Count)
                        {
                            number = two;
                            ++last;
                        }
                    }
                    if (number == 0 || number > captures.Count) continue;
                    conversion?.Charge(1);
                    insert = captures.Get(match, number).ValueSpan;
                    break;
                default: continue;
            }
            output.Append(template.AsSpan(literalStart, i - literalStart));
            output.Append(insert);
            i = last;
            literalStart = last + 1;
        }
        output.Append(template.AsSpan(literalStart));
    }
}
