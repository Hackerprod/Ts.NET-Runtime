using System.Text;

namespace TypeSharp.IR;

// Tagged-only TSBC ASCII framing: 8 hex digits count, then raw length + raw
// units, and a cooked presence marker with optional length + cooked units.
internal static class TemplateDescriptor
{
    internal const int MaxSlots = 65_536;
    internal const int MaxUnits = 1_048_576;
    internal const int MaxEncodedLength = 8 + MaxSlots * 17 + MaxUnits * 4;

    internal readonly record struct Shape(int Slots, int Units);

    internal static bool HasUnpairedSurrogate(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (char.IsLowSurrogate(text[i]) || i + 1 == text.Length || !char.IsLowSurrogate(text[i + 1]))
                return true;
            i++;
        }
        return false;
    }

    internal static string Encode(IReadOnlyList<(string Raw, string? Cooked)> segments)
    {
        long units = 0;
        if (segments.Count is < 1 or > MaxSlots)
            throw new InvalidOperationException("Template slot limit exceeded");
        foreach (var (raw, cooked) in segments)
        {
            units += (long)raw.Length + (cooked?.Length ?? 0);
            if (units > MaxUnits)
                throw new InvalidOperationException("Template code unit limit exceeded");
        }

        var text = new StringBuilder(checked(8 + segments.Count * 17 + (int)units * 4));
        WriteHex(text, segments.Count, 8);
        foreach (var (raw, cooked) in segments)
        {
            Write(raw);
            text.Append(cooked is null ? '0' : '1');
            if (cooked != null) Write(cooked);
        }
        return text.ToString();

        void Write(string value)
        {
            WriteHex(text, value.Length, 8);
            foreach (char c in value) WriteHex(text, c, 4);
        }
    }

    private static void WriteHex(StringBuilder target, int value, int digits)
    {
        const string alphabet = "0123456789abcdef";
        for (int shift = 4 * (digits - 1); shift >= 0; shift -= 4)
            target.Append(alphabet[(value >> shift) & 15]);
    }

    internal static bool TryInspect(string? descriptor, out Shape shape, Action? poll = null)
    {
        shape = default;
        if (descriptor is null || descriptor.Length is < 17 or > MaxEncodedLength)
            return false;
        var span = descriptor.AsSpan();
        int offset = 0, units = 0;
        if (!ReadHex(span, ref offset, 8, out int count) || count is < 1 or > MaxSlots ||
            count > (span.Length - offset) / 9)
            return false;
        for (int i = 0; i < count; i++)
        {
            if ((i & 255) == 0) poll?.Invoke();
            if (!InspectText(span, ref offset, ref units, poll) || offset >= span.Length)
                return false;
            switch (span[offset++])
            {
                case '0': break;
                case '1':
                    if (!InspectText(span, ref offset, ref units, poll)) return false;
                    break;
                default: return false;
            }
        }
        if (offset != span.Length) return false;
        shape = new Shape(count, units);
        return true;
    }

    private static bool InspectText(ReadOnlySpan<char> span, ref int offset, ref int units, Action? poll)
    {
        if (!ReadHex(span, ref offset, 8, out int length) ||
            length > MaxUnits - units || length > (span.Length - offset) / 4)
            return false;
        units += length;
        int chars = length * 4;
        for (int i = 0; i < chars; i++)
        {
            if ((i & 4095) == 0) poll?.Invoke();
            if (Hex(span[offset + i]) < 0) return false;
        }
        offset += chars;
        return true;
    }

    internal static string DecodeText(string descriptor, ref int offset, Action poll)
    {
        if (!ReadHex(descriptor, ref offset, 8, out int length))
            throw new InvalidOperationException("Template descriptor was not verified");
        int start = offset;
        offset += length * 4;
        return string.Create(length, (descriptor, start, poll), static (dest, state) =>
        {
            int ip = state.start;
            for (int i = 0; i < dest.Length; i++)
            {
                if ((i & 255) == 0) state.poll();
                if (!ReadHex(state.descriptor, ref ip, 4, out int value))
                    throw new InvalidOperationException("Template descriptor was not verified");
                dest[i] = (char)value;
            }
        });
    }

    private static bool ReadHex(ReadOnlySpan<char> span, ref int offset, int width, out int value)
    {
        value = 0;
        if (span.Length - offset < width) return false;
        for (int i = 0; i < width; i++)
        {
            int digit = Hex(span[offset++]);
            if (digit < 0 || value > (int.MaxValue - digit) / 16) return false;
            value = value * 16 + digit;
        }
        return true;
    }

    private static int Hex(char c) => c is >= '0' and <= '9' ? c - '0' :
        c is >= 'a' and <= 'f' ? c - 'a' + 10 : -1;
}
