using System.Text;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

// ECMA-262 encodeURI / encodeURIComponent / decodeURI / decodeURIComponent.
internal static class NativeUri
{
    // Builtin call sites carry these operands (the binder sets them as the TargetName of the
    // global symbol), so a user function named encodeURIComponent is an ordinary function
    // and never collides with the builtin, in any module.
    internal const string Prefix = "$uri::";
    internal const string EncodeComponent = Prefix + "encodeURIComponent";
    internal const string DecodeComponent = Prefix + "decodeURIComponent";
    internal const string Encode = Prefix + "encodeURI";
    internal const string Decode = Prefix + "decodeURI";
    // Output characters allowed per call; larger inputs raise RangeError.
    internal const long MaxChars = 1L << 28;

    internal static bool IsName(string name) =>
        name is EncodeComponent or DecodeComponent or Encode or Decode;

    private const string Unreserved = "-_.!~*'()";
    private const string Reserved = ";/?:@&=+$,#";
    private const string HexUpper = "0123456789ABCDEF";

    internal static TsValue Invoke(string name, TsValue[] args, ExecutionContext? context)
    {
        string text = ToText(args.Length == 0 ? TsValue.Void : args[0]);
        context?.CheckCancellation();
        string result = name switch
        {
            EncodeComponent => EncodeText(text, keepReserved: false),
            Encode => EncodeText(text, keepReserved: true),
            DecodeComponent => DecodeText(text, keepReserved: false),
            _ => DecodeText(text, keepReserved: true),
        };
        if (context is not null)
        {
            // The result is transient; only enforce the memory ceiling.
            long limit = Math.Min(context.Heap.MaxBytes, context.Limits.MaximumMemoryBytes);
            if (context.Heap.LogicalBytes + (long)result.Length * 2 > limit)
                throw Builtins.ScriptRangeError("URI result exceeds the memory limit");
        }
        return TsValue.FromString(result);
    }

    internal static string ToText(TsValue value) => value switch
    {
        TsStringValue s => s.Value,
        TsVoid => "undefined",
        _ => ((TsStringValue)NativeString.ConvertValue([value])).Value,
    };

    internal static TsThrownException Malformed() => Builtins.ArrayScriptError("URIError", "URI malformed");

    private static string EncodeText(string s, bool keepReserved)
    {
        if (s.Length > MaxChars / 12) throw Builtins.ScriptRangeError("URI input exceeds the supported size");
        var sb = new StringBuilder(s.Length + 16);
        Span<byte> utf8 = stackalloc byte[4];
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c < 0x80 && (char.IsAsciiLetterOrDigit(c) || Unreserved.Contains(c) ||
                    (keepReserved && Reserved.Contains(c))))
            {
                sb.Append(c);
                continue;
            }
            int cp = c;
            if (char.IsLowSurrogate(c)) throw Malformed();
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])) throw Malformed();
                cp = char.ConvertToUtf32(c, s[++i]);
            }
            int n = new Rune(cp).EncodeToUtf8(utf8);
            for (int k = 0; k < n; k++)
                sb.Append('%').Append(HexUpper[utf8[k] >> 4]).Append(HexUpper[utf8[k] & 15]);
        }
        return sb.ToString();
    }

    private static int Hex(char c) =>
        c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;

    private static int Byte(string s, int i)
    {
        if (i + 2 >= s.Length) throw Malformed();
        if (s[i] != '%') throw Malformed();
        int h = Hex(s[i + 1]), l = Hex(s[i + 2]);
        if (h < 0 || l < 0) throw Malformed();
        return h * 16 + l;
    }

    private static string DecodeText(string s, bool keepReserved)
    {
        if (s.IndexOf('%') < 0) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c != '%') { sb.Append(c); continue; }
            int start = i;
            int b = Byte(s, i);
            i += 2;
            if (b < 0x80)
            {
                if (keepReserved && Reserved.Contains((char)b)) sb.Append(s, start, 3);
                else sb.Append((char)b);
                continue;
            }
            int extra, min, cp;
            if (b >= 0xC2 && b <= 0xDF) { extra = 1; cp = b & 0x1F; min = 0x80; }
            else if (b >= 0xE0 && b <= 0xEF) { extra = 2; cp = b & 0x0F; min = 0x800; }
            else if (b >= 0xF0 && b <= 0xF4) { extra = 3; cp = b & 0x07; min = 0x10000; }
            else throw Malformed(); // 80..BF stray continuation, C0, C1, F5..FF
            for (int k = 0; k < extra; k++)
            {
                int cb = Byte(s, i + 1);
                if ((cb & 0xC0) != 0x80) throw Malformed();
                cp = (cp << 6) | (cb & 0x3F);
                i += 3;
            }
            if (cp < min || cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF)) throw Malformed();
            sb.Append(char.ConvertFromUtf32(cp));
        }
        return sb.ToString();
    }
}
