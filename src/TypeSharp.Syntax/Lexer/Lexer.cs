using System.Globalization;
using System.Numerics;

namespace TypeSharp.Syntax;

public sealed class Lexer
{
    private readonly string _source;
    private readonly string _fileName;
    private int _position;
    private int _line = 1;
    private int _column = 1;

    private static readonly Dictionary<string, TokenKind> Keywords = new()
    {
        ["void"] = TokenKind.VoidKeyword,
        ["bool"] = TokenKind.BoolKeyword,
        ["int8"] = TokenKind.Int8Keyword,
        ["uint8"] = TokenKind.UInt8Keyword,
        ["int16"] = TokenKind.Int16Keyword,
        ["uint16"] = TokenKind.UInt16Keyword,
        ["int32"] = TokenKind.Int32Keyword,
        ["uint32"] = TokenKind.UInt32Keyword,
        ["int64"] = TokenKind.Int64Keyword,
        ["uint64"] = TokenKind.UInt64Keyword,
        ["float32"] = TokenKind.Float32Keyword,
        ["float64"] = TokenKind.Float64Keyword,
        ["decimal"] = TokenKind.DecimalKeyword,
        ["bigint"] = TokenKind.BigintKeyword,
        ["boolean"] = TokenKind.BoolKeyword,
        ["string"] = TokenKind.StringKeyword,
        ["bytes"] = TokenKind.BytesKeyword,
        ["datetime"] = TokenKind.DateTimeKeyword,
        ["guid"] = TokenKind.GuidKeyword,
        ["number"] = TokenKind.NumberKeyword,
        ["any"] = TokenKind.AnyKeyword,
        ["true"] = TokenKind.TrueLiteral,
        ["false"] = TokenKind.FalseLiteral,
        ["null"] = TokenKind.NullLiteral,
        ["export"] = TokenKind.ExportKeyword,
        ["import"] = TokenKind.ImportKeyword,
        ["from"] = TokenKind.FromKeyword,
        ["as"] = TokenKind.AsKeyword,
        ["default"] = TokenKind.DefaultKeyword,
        ["class"] = TokenKind.ClassKeyword,
        ["extends"] = TokenKind.ExtendsKeyword,
        ["interface"] = TokenKind.InterfaceKeyword,
        ["enum"] = TokenKind.EnumKeyword,
        ["type"] = TokenKind.TypeKeyword,
        ["func"] = TokenKind.FuncKeyword,
        ["function"] = TokenKind.FuncKeyword,
        ["async"] = TokenKind.AsyncKeyword,
        ["await"] = TokenKind.AwaitKeyword,
        ["return"] = TokenKind.ReturnKeyword,
        ["if"] = TokenKind.IfKeyword,
        ["else"] = TokenKind.ElseKeyword,
        ["switch"] = TokenKind.SwitchKeyword,
        ["case"] = TokenKind.CaseKeyword,
        ["while"] = TokenKind.WhileKeyword,
        ["do"] = TokenKind.DoKeyword,
        ["for"] = TokenKind.ForKeyword,
        ["break"] = TokenKind.BreakKeyword,
        ["continue"] = TokenKind.ContinueKeyword,
        ["in"] = TokenKind.InKeyword,
        ["of"] = TokenKind.OfKeyword,
        ["new"] = TokenKind.NewKeyword,
        ["this"] = TokenKind.ThisKeyword,
        ["super"] = TokenKind.SuperKeyword,
        ["static"] = TokenKind.StaticKeyword,
        ["abstract"] = TokenKind.AbstractKeyword,
        ["private"] = TokenKind.PrivateKeyword,
        ["public"] = TokenKind.PublicKeyword,
        ["protected"] = TokenKind.ProtectedKeyword,
        ["readonly"] = TokenKind.ReadonlyKeyword,
        ["get"] = TokenKind.GetKeyword,
        ["set"] = TokenKind.SetKeyword,
        ["let"] = TokenKind.LetKeyword,
        ["const"] = TokenKind.ConstKeyword,
        ["match"] = TokenKind.MatchKeyword,
        ["throw"] = TokenKind.ThrowKeyword,
        ["try"] = TokenKind.TryKeyword,
        ["catch"] = TokenKind.CatchKeyword,
        ["finally"] = TokenKind.FinallyKeyword,
        ["yield"] = TokenKind.YieldKeyword,
        ["delete"] = TokenKind.DeleteKeyword,
    };

    public Lexer(string source, string fileName = "<input>")
    {
        _source = source;
        _fileName = fileName;
    }

    public List<Token> Tokenize()
    {
        var tokens = new List<Token>();
        int? previousTokenEndLine = null;
        int previousTokenEndOffset = 0;
        while (_position < _source.Length)
        {
            // RT-41: a `/` that cannot be a division (decided from the previous significant
            // token) starts a regular expression literal, scanned here as raw source so that
            // quotes, backticks, `//` and `/=` inside it never reach the ordinary scanner.
            var token = Peek() == '/' && Peek(1) is not ('/' or '*') && RegexAllowedAfter(tokens) &&
                TryReadRegexLiteral(CurrentLocation(), out var regex)
                ? regex
                : ReadNextToken();
            if (token.Kind != TokenKind.Whitespace && token.Kind != TokenKind.Comment && token.Kind != TokenKind.NewLine)
            {
                if (token.Kind == TokenKind.OpenParen)
                    _parens.Push(tokens.Count == 0 ? ParenKind.Plain : tokens[^1].Kind switch
                    {
                        TokenKind.IfKeyword or TokenKind.WhileKeyword => ParenKind.Control,
                        TokenKind.ForKeyword => ParenKind.For,
                        _ => ParenKind.Plain
                    });
                else if (token.Kind == TokenKind.CloseParen && _parens.Count > 0 && _parens.Pop() != ParenKind.Plain)
                    _controlCloseParens.Add(token.Location.Offset);
                if (token.Kind == TokenKind.Bang && previousTokenEndLine is int endLine)
                    token.HasPrecedingLineTerminator = token.Location.Line != endLine;
                int gap = token.Location.Offset - previousTokenEndOffset;
                if (gap > 0 && _source.AsSpan(previousTokenEndOffset, gap).IndexOfAnyExcept(' ') < 0)
                    token.LeadingPlainSpaces = gap;
                tokens.Add(token);
                // A multiline token can end on the same line as the following Bang.
                previousTokenEndLine = _line;
                previousTokenEndOffset = _position;
            }
        }
        tokens.Add(new Token(TokenKind.EOF, "", CurrentLocation()));
        return tokens;
    }

    private enum ParenKind { Plain, Control, For }

    // Open parentheses, innermost last, and the offsets of the `)` that closed an
    // `if (`, `while (` or `for (` head (a regex, not a division, may follow those).
    private readonly Stack<ParenKind> _parens = new();
    private readonly HashSet<int> _controlCloseParens = new();

    private bool IsControlClose(Token token) =>
        token.Kind == TokenKind.CloseParen && _controlCloseParens.Contains(token.Location.Offset);

    // Regex-vs-division from the previous significant token. Contextual words: `of` is a
    // keyword token everywhere, so it only introduces an operand inside a `for (` head
    // (`const of = 1; of / 2` stays a division); `yield`/`await` are always operators here.
    private bool RegexAllowedAfter(List<Token> tokens)
    {
        if (tokens.Count == 0) return true;
        var prev = tokens[^1];
        if (tokens.Count > 1 && tokens[^2].Kind is TokenKind.Dot or TokenKind.QuestionDot)
            return false; // o.return / 2
        switch (prev.Kind)
        {
            case TokenKind.Identifier:
                return prev.Text is "typeof" or "instanceof"; // word operators are identifier tokens here
            case TokenKind.TypeIdentifier or TokenKind.StringLiteral or TokenKind.IntegerLiteral
                or TokenKind.FloatLiteral or TokenKind.BytesLiteral or TokenKind.TrueLiteral
                or TokenKind.FalseLiteral or TokenKind.NullLiteral or TokenKind.TemplateLiteral
                or TokenKind.TemplateRegex or TokenKind.CloseBracket or TokenKind.ThisKeyword
                or TokenKind.SuperKeyword or TokenKind.PlusPlus or TokenKind.MinusMinus:
                return false;
            case TokenKind.CloseParen:
                return IsControlClose(prev);
            case TokenKind.Bang:
                // `x! / 2` (non-null assertion) is a division; `if (x) !/z/.test(s)` and
                // `typeof !/z/` are not. A line break makes the `!` a prefix operator.
                if (tokens.Count < 2 || prev.HasPrecedingLineTerminator) return true;
                var before = tokens[^2];
                return !(before.Kind is TokenKind.CloseBracket ||
                         before.Kind == TokenKind.Identifier && before.Text is not ("typeof" or "instanceof") ||
                         before.Kind == TokenKind.CloseParen && !IsControlClose(before));
            case TokenKind.OfKeyword:
                return _parens.Count > 0 && _parens.Peek() == ParenKind.For;
            case TokenKind.ReturnKeyword or TokenKind.VoidKeyword or TokenKind.DeleteKeyword
                or TokenKind.InKeyword or TokenKind.InstanceofKeyword or TokenKind.ThrowKeyword
                or TokenKind.CaseKeyword or TokenKind.DoKeyword or TokenKind.ElseKeyword
                or TokenKind.YieldKeyword or TokenKind.AwaitKeyword or TokenKind.DefaultKeyword
                or TokenKind.NewKeyword:
                return true;
            default:
                // Punctuation and operators (OpenParen..QuestionQuestionEquals, which includes `}`);
                // any other keyword-like token (get, set, type, number, ...) reads as a name.
                return prev.Kind is >= TokenKind.OpenParen and <= TokenKind.QuestionQuestionEquals;
        }
    }

    private Token ReadNextToken()
    {
        var start = CurrentLocation();
        char c = Peek();

        if (IsLineTerminator(c))
        {
            ConsumeLineTerminator();
            return new Token(TokenKind.NewLine, _source[start.Offset.._position], start);
        }

        if (IsHorizontalWhitespace(c))
        {
            SkipWhitespace();
            return new Token(TokenKind.Whitespace, " ", start);
        }

        if (c == '/' && Peek(1) == '/')
        {
            SkipLineComment();
            return new Token(TokenKind.Comment, "", start);
        }

        if (c == '/' && Peek(1) == '*')
        {
            SkipBlockComment();
            return new Token(TokenKind.Comment, "", start);
        }

        if (c == '`')
            return ReadTemplateLiteral(start);

        if (c == '"' || c == '\'')
            return ReadString(start);

        if (c == '0' && IsIntegerBasePrefix(Peek(1)))
            return ReadPrefixedInteger(start);

        if (c == '.' && char.IsDigit(Peek(1)))
            return ReadLeadingDotNumber(start);

        if (char.IsDigit(c))
            return ReadNumber(start);

        if (char.IsLetter(c) || c is '_' or '$' or '@')
            return ReadIdentifier(start);

        return ReadOperator(start);
    }

    private Token ReadLeadingDotNumber(SourceLocation start)
    {
        int length = 1;
        bool valid = ReadLeadingDotDigitRun(ref length);

        if (valid && Peek(length) is 'e' or 'E')
        {
            length++;
            if (Peek(length) is '+' or '-')
                length++;
            valid = ReadLeadingDotDigitRun(ref length);
        }

        // Do not reinterpret malformed ordinary Numbers as custom suffixed literals
        // or return a valid prefix. Leave punctuation for the next token.
        while (char.IsLetterOrDigit(Peek(length)) || Peek(length) == '_')
        {
            valid = false;
            length++;
        }

        string text = _source.Substring(_position, length);
        _position += length;
        _column += length;

        if (valid && double.TryParse(text.Replace("_", ""),
                NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture,
                out double value))
            return new Token(TokenKind.FloatLiteral, text, start, value);

        return new Token(TokenKind.Error, text, start);
    }

    private bool ReadLeadingDotDigitRun(ref int offset)
    {
        if (!char.IsAsciiDigit(Peek(offset)))
            return false;

        do
        {
            offset++;
            if (Peek(offset) == '_' && char.IsAsciiDigit(Peek(offset + 1)))
                offset++;
        } while (char.IsAsciiDigit(Peek(offset)));

        return true;
    }

    private Token ReadNumber(SourceLocation start)
    {
        int numberStart = _position;
        bool startsWithZero = Peek() == '0';
        int firstSeparator = -1;
        ReadDecimalDigitRun(!startsWithZero, ref firstSeparator);
        bool firstSeparatorInWholePart = firstSeparator >= 0;
        // A single zero is an ordinary whole part; keep other leading-zero spellings ungrouped.
        bool allowSeparators = !startsWithZero || _position == numberStart + 1;
        bool isFloat = false;

        if (Peek() == '.' && char.IsDigit(Peek(1)))
        {
            isFloat = true;
            _position++;
            ReadDecimalDigitRun(allowSeparators, ref firstSeparator);
        }
        else if (Peek() == '.' && CanEndDecimalAtPoint(numberStart))
        {
            isFloat = true;
            _position++;
        }

        if (Peek() == 'e' || Peek() == 'E')
        {
            isFloat = true;
            _position++;
            if (Peek() == '+' || Peek() == '-')
                _position++;
            ReadDecimalDigitRun(allowSeparators, ref firstSeparator);
        }

        // Grouping is for ordinary Number literals only. Retain the old split if
        // scanning farther would reach an existing suffix branch.
        if (firstSeparator >= 0 &&
            ((!isFloat && Peek() == 'n') ||
             (Peek() == 'u' && Peek(1) == '6' && Peek(2) == '4') ||
             (Peek() == 'i' && Peek(1) == '6' && Peek(2) == '4') ||
             Peek() == 'm'))
        {
            _position = firstSeparator;
            isFloat = !firstSeparatorInWholePart;
            firstSeparator = -1;
        }

        string text = _source[numberStart.._position];
        _column += text.Length;

        if (!isFloat && Peek() == 'n')
        {
            _position++;
            _column++;
            var bigintValue = BigInteger.Parse(text, CultureInfo.InvariantCulture);
            return new Token(TokenKind.IntegerLiteral, text + "n", start, bigintValue);
        }

        if (Peek() == 'u' && Peek(1) == '6' && Peek(2) == '4')
        {
            _position += 3;
            _column += 3;
            string u64Text = text;
            ulong u64Value = ulong.Parse(u64Text, NumberStyles.None, CultureInfo.InvariantCulture);
            var tok64 = new Token(TokenKind.IntegerLiteral, u64Text + "u64", start, u64Value);
            return tok64;
        }

        if (Peek() == 'i' && Peek(1) == '6' && Peek(2) == '4')
        {
            _position += 3;
            _column += 3;
            string i64Text = text;
            long i64Value = long.Parse(i64Text, NumberStyles.None, CultureInfo.InvariantCulture);
            var tokI64 = new Token(TokenKind.IntegerLiteral, i64Text + "i64", start, i64Value);
            return tokI64;
        }

        if (Peek() == 'm')
        {
            _position++;
            _column++;
            decimal decValue = decimal.Parse(text, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture);
            return new Token(TokenKind.FloatLiteral, text + "m", start, decValue);
        }

        string numericText = firstSeparator < 0 ? text : text.Replace("_", "");
        object value;
        if (isFloat)
        {
            value = double.Parse(numericText, System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            long parsed = long.Parse(numericText, NumberStyles.None, CultureInfo.InvariantCulture);
            value = parsed;
        }

        var tok = new Token(isFloat ? TokenKind.FloatLiteral : TokenKind.IntegerLiteral, text, start, value);
        return tok;
    }

    private bool CanEndDecimalAtPoint(int numberStart)
    {
        int next = _position + 1;
        while (next < _source.Length && IsHorizontalWhitespace(_source[next]))
            next++;

        // Preserve member access across trivia and leave comments and line breaks alone.
        if (next < _source.Length)
        {
            char boundary = _source[next];
            if (boundary is not (';' or ',' or ')' or ']' or '}' or ':' or '+' or '-' or '*' or '/' or '%'))
                return false;
            if (boundary == '/' && next + 1 < _source.Length && _source[next + 1] is '/' or '*')
                return false;
        }

        // ReadDecimalDigitRun already enforces interdigit separators, but also reads Unicode digits.
        char first = _source[numberStart];
        if (first == '0')
            return _position == numberStart + 1;
        if (first is not (>= '1' and <= '9'))
            return false;
        for (int i = numberStart + 1; i < _position; i++)
        {
            if (!char.IsAsciiDigit(_source[i]) && _source[i] != '_')
                return false;
        }
        return true;
    }

    private void ReadDecimalDigitRun(bool allowSeparators, ref int firstSeparator)
    {
        int runStart = _position;
        while (_position < _source.Length)
        {
            if (char.IsDigit(Peek()))
            {
                _position++;
            }
            else if (allowSeparators && Peek() == '_' && _position > runStart &&
                     char.IsAsciiDigit(_source[_position - 1]) && char.IsAsciiDigit(Peek(1)))
            {
                if (firstSeparator < 0)
                    firstSeparator = _position;
                _position++;
            }
            else
            {
                break;
            }
        }
    }

    private Token ReadPrefixedInteger(SourceLocation start)
    {
        char prefix = Peek(1);
        int radix = char.ToLowerInvariant(prefix) switch
        {
            'x' => 16,
            'b' => 2,
            'o' => 8,
            _ => throw new InvalidOperationException($"Unsupported integer prefix '{prefix}'")
        };

        _position += 2;
        var sb = new System.Text.StringBuilder();
        sb.Append('0');
        sb.Append(prefix);

        var digits = new System.Text.StringBuilder();
        while (_position < _source.Length)
        {
            char digit = Peek();
            if (digit == '_')
            {
                sb.Append(digit);
                _position++;
                continue;
            }

            if (!IsDigitForRadix(digit, radix))
            {
                break;
            }

            sb.Append(digit);
            digits.Append(digit);
            _position++;
        }

        if (digits.Length == 0)
        {
            return new Token(TokenKind.IntegerLiteral, sb.ToString(), start, 0L);
        }

        bool isBigInt = Peek() == 'n';
        if (isBigInt)
        {
            sb.Append('n');
            _position++;
        }

        var text = sb.ToString();
        _column += text.Length;
        var parsed = ParseIntegerDigits(digits.ToString(), radix);
        if (isBigInt)
        {
            return new Token(TokenKind.IntegerLiteral, text, start, parsed);
        }

        return new Token(TokenKind.IntegerLiteral, text, start, (long)parsed);
    }

    private static bool IsIntegerBasePrefix(char c) =>
        c is 'x' or 'X' or 'b' or 'B' or 'o' or 'O';

    private static bool IsDigitForRadix(char c, int radix)
    {
        int value = c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            >= 'A' and <= 'F' => c - 'A' + 10,
            _ => -1
        };

        return value >= 0 && value < radix;
    }

    private static BigInteger ParseIntegerDigits(string digits, int radix)
    {
        BigInteger value = BigInteger.Zero;
        foreach (var digit in digits)
        {
            value *= radix;
            value += digit switch
            {
                >= '0' and <= '9' => digit - '0',
                >= 'a' and <= 'f' => digit - 'a' + 10,
                >= 'A' and <= 'F' => digit - 'A' + 10,
                _ => 0
            };
        }

        return value;
    }

    private Token ReadString(SourceLocation start)
    {
        char quote = Peek();
        _position++;
        _column++;
        var sb = new System.Text.StringBuilder();

        while (_position < _source.Length && Peek() != quote)
        {
            if (Peek() == '\\')
            {
                _position++;
                _column++;
                if (IsLineTerminator(Peek()))
                {
                    ConsumeLineTerminator();
                    continue;
                }

                if (Peek() == 'x')
                {
                    int high = HexNibble(Peek(1));
                    int low = HexNibble(Peek(2));
                    if (high >= 0 && low >= 0)
                    {
                        sb.Append((char)((high << 4) | low));
                        _position += 3;
                        _column += 3;
                        continue;
                    }
                }

                if (Peek() == 'u' &&
                    TryReadUnicodeEscape(_source.AsSpan(_position), out int width, out int value))
                {
                    if (value <= 0xFFFF)
                        sb.Append((char)value);
                    else
                        sb.Append(char.ConvertFromUtf32(value));
                    _position += width;
                    _column += width;
                    continue;
                }

                sb.Append(Peek() switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    'b' => '\b',
                    'f' => '\f',
                    'v' => '\v',
                    '\\' => '\\',
                    '\'' => '\'',
                    '"' => '"',
                    '`' => '`',
                    '0' => '\0',
                    _ => Peek()
                });
            }
            else
            {
                sb.Append(Peek());
            }
            _position++;
            _column++;
        }

        if (_position < _source.Length)
        {
            _position++;
            _column++;
        }

        return new Token(TokenKind.StringLiteral, sb.ToString(), start, sb.ToString());

        // Probe without moving the raw cursor; failures use the existing fallback.
        static bool TryReadUnicodeEscape(ReadOnlySpan<char> raw, out int width, out int value)
        {
            width = 0;
            value = 0;
            if (raw.Length > 1 && raw[1] == '{')
            {
                int i = 2;
                for (; i < raw.Length && raw[i] != '}'; i++)
                {
                    int nibble = HexNibble(raw[i]);
                    if (nibble < 0)
                        return false;
                    value = value * 16 + nibble;
                    if (value > 0x10FFFF)
                        return false;
                }

                if (i == 2 || i == raw.Length)
                    return false;
                width = i + 1;
                return true;
            }

            if (raw.Length < 5)
                return false;
            for (int i = 1; i <= 4; i++)
            {
                int nibble = HexNibble(raw[i]);
                if (nibble < 0)
                    return false;
                value = value * 16 + nibble;
            }

            width = 5;
            return true;
        }

        static int HexNibble(char c) => c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'A' and <= 'F' => c - 'A' + 10,
            >= 'a' and <= 'f' => c - 'a' + 10,
            _ => -1
        };
    }

    // Backtick template: cooked text and escaped-dollar offsets travel in
    // one token so the parser can find only genuine interpolations.
    private int _templateDepth;

    private Token ReadTemplateLiteral(SourceLocation start)
    {
        // Nested templates share this scanner. Cap recursion independently of text length.
        if (_templateDepth >= 128)
        {
            TakeChar();
            return new Token(TokenKind.Error, "Template nesting limit exceeded", start);
        }
        _templateDepth++;
        try { return ScanTemplate(start); }
        finally { _templateDepth--; }
    }

    private Token ScanTemplate(SourceLocation start)
    {
        TakeChar();
        var segments = System.Collections.Immutable.ImmutableArray.CreateBuilder<TemplateSegment>();
        var substitutions = System.Collections.Immutable.ImmutableArray.CreateBuilder<System.Collections.Immutable.ImmutableArray<Token>>();
        while (_position < _source.Length)
        {
            var segmentStart = CurrentLocation();
            var cooked = new System.Text.StringBuilder();
            bool valid = true;
            while (_position < _source.Length && Peek() != '`' && !(Peek() == '$' && Peek(1) == '{'))
            {
                char c = Peek();
                if (IsLineTerminator(c))
                {
                    ConsumeLineTerminator();
                    cooked.Append(c == '\r' ? '\n' : c);
                    continue;
                }
                TakeChar();
                if (c != '\\')
                {
                    cooked.Append(c);
                    continue;
                }
                if (_position >= _source.Length)
                    break;
                c = Peek();
                if (IsLineTerminator(c))
                {
                    ConsumeLineTerminator();
                    continue;
                }
                TakeChar();
                if (c is 'x' or 'u')
                {
                    bool braced = c == 'u' && Peek() == '{';
                    if (braced) TakeChar();
                    int count = 0, code = 0;
                    while ((braced || count < (c == 'x' ? 2 : 4)) && HexDigit(Peek()) is int digit && digit >= 0)
                    {
                        TakeChar();
                        count++;
                        if (code <= 0x10ffff) code = code * 16 + digit;
                    }
                    bool closed = !braced || Peek() == '}';
                    if (braced && closed) TakeChar();
                    if (!closed || count == 0 || (braced ? code > 0x10ffff : count != (c == 'x' ? 2 : 4)))
                        valid = false;
                    else if (code <= 0xffff)
                        cooked.Append((char)code);
                    else
                        cooked.Append(char.ConvertFromUtf32(code));
                }
                else if (char.IsAsciiDigit(c))
                {
                    if (c == '0' && !char.IsAsciiDigit(Peek()))
                        cooked.Append('\0');
                    else
                        valid = false;
                }
                else
                    cooked.Append(c switch
                    {
                        'n' => '\n', 'r' => '\r', 't' => '\t', 'b' => '\b', 'f' => '\f', 'v' => '\v', _ => c
                    });
            }

            var end = CurrentLocation();
            var raw = _source[segmentStart.Offset..end.Offset].Replace("\r\n", "\n").Replace('\r', '\n');
            segments.Add(new TemplateSegment(raw, valid ? cooked.ToString() : null, new SourceRange(segmentStart, end)));
            if (_position >= _source.Length) break;
            if (Peek() == '`')
            {
                TakeChar();
                var parts = new TemplateToken(segments.ToImmutable(), substitutions.ToImmutable(), end);
                // Public Text and Value keep the historical flat lexer view.
                // Only Template controls parsing, cooking, and substitution spans.
                string legacy = LegacyTemplateText(_source.AsSpan(start.Offset + 1, end.Offset - start.Offset - 1));
                return new Token(TokenKind.TemplateLiteral, legacy, start, legacy) { Template = parts };
            }

            TakeChar(); TakeChar();
            if (!TryScanTemplateSubstitution(out var tokens)) break;
            substitutions.Add(tokens);
        }

        return new Token(TokenKind.Error, "Unterminated template literal", start);
    }

    private static string LegacyTemplateText(ReadOnlySpan<char> inner)
    {
        if (inner.IndexOf('\\') < 0)
            return inner.ToString();

        var text = new System.Text.StringBuilder(inner.Length);
        for (int i = 0; i < inner.Length; i++)
        {
            char c = inner[i];
            if (c == '\\' && i + 1 < inner.Length)
                c = inner[++i] switch { 'n' => '\n', 'r' => '\r', 't' => '\t', var other => other };
            text.Append(c);
        }
        return text.ToString();
    }

    private bool TryScanTemplateSubstitution(out System.Collections.Immutable.ImmutableArray<Token> result)
    {
        var tokens = System.Collections.Immutable.ImmutableArray.CreateBuilder<Token>();
        int braces = 0;
        bool operand = true;
        TokenKind? previous = null;
        int previousEndLine = _line, previousEndOffset = _position;
        while (_position < _source.Length)
        {
            var start = CurrentLocation();
            if (Peek() == '}' && braces == 0)
            {
                tokens.Add(new Token(TokenKind.EOF, "", start));
                TakeChar();
                result = tokens.ToImmutable();
                return true;
            }

            var token = operand && Peek() == '/' && Peek(1) is not ('/' or '*') &&
                TryReadRegexLiteral(start, out var regex) ? regex : ReadNextToken();
            if (token.Kind is TokenKind.Whitespace or TokenKind.Comment or TokenKind.NewLine)
                continue;
            if (token.Kind == TokenKind.OpenBrace) braces++;
            else if (token.Kind == TokenKind.CloseBrace) braces--;
            if (token.Kind == TokenKind.Bang) token.HasPrecedingLineTerminator = start.Line != previousEndLine;
            int gap = start.Offset - previousEndOffset;
            if (gap > 0 && _source.AsSpan(previousEndOffset, gap).IndexOfAnyExcept(' ') < 0)
                token.LeadingPlainSpaces = gap;
            tokens.Add(token);
            previousEndOffset = _position;
            previousEndLine = _line;
            // Dot member names can be keyword tokens (e.g. o.return / 2).
            operand = token.Kind is TokenKind.OpenParen or TokenKind.OpenBracket ||
                previous is not (TokenKind.Dot or TokenKind.QuestionDot) && token.Kind switch
            {
                TokenKind.Identifier or TokenKind.TypeIdentifier or TokenKind.StringLiteral or TokenKind.IntegerLiteral
                    or TokenKind.FloatLiteral or TokenKind.BytesLiteral or TokenKind.TrueLiteral or TokenKind.FalseLiteral
                    or TokenKind.NullLiteral or TokenKind.TemplateLiteral or TokenKind.TemplateRegex
                    or TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.CloseBrace or TokenKind.ThisKeyword
                    or TokenKind.SuperKeyword or TokenKind.PlusPlus or TokenKind.MinusMinus => false,
                TokenKind.Bang => operand || token.HasPrecedingLineTerminator,
                _ => true
            };
            previous = token.Kind;
        }
        result = default;
        return false;
    }

    // Scans `/body/flags` at an operand boundary (main token loop and template substitutions).
    // The regex text stays opaque, including brackets, quotes and escaped delimiters. Fails
    // (the caller then lexes a division) when no closing `/` precedes the end of the line.
    private bool TryReadRegexLiteral(SourceLocation start, out Token token)
    {
        token = null!;
        bool inClass = false, escaped = false;
        for (int i = _position + 1; i < _source.Length && !IsLineTerminator(_source[i]); i++)
        {
            char c = _source[i];
            if (escaped) { escaped = false; continue; }
            if (c == '\\') { escaped = true; continue; }
            if (c == '[') inClass = true;
            else if (c == ']') inClass = false;
            else if (c == '/' && !inClass)
            {
                int end = i + 1;
                while (end < _source.Length && char.IsAsciiLetter(_source[end])) end++;
                var data = new TemplateRegex(_source[(_position + 1)..i], _source[(i + 1)..end]);
                _column += end - _position;
                _position = end;
                token = new Token(TokenKind.TemplateRegex, _source[start.Offset..end], start, data);
                return true;
            }
        }
        return false;
    }

    private char TakeChar()
    {
        _column++;
        return _source[_position++];
    }

    private static int HexDigit(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'A' and <= 'F' => c - 'A' + 10,
        >= 'a' and <= 'f' => c - 'a' + 10,
        _ => -1
    };

    private Token ReadIdentifier(SourceLocation start)
    {
        var sb = new System.Text.StringBuilder();
        bool isAt = Peek() == '@';
        if (isAt)
        {
            sb.Append(Peek());
            _position++;
            _column++;
        }

        int contentStart = _position;
        while (_position < _source.Length)
        {
            char c = Peek();
            if (!char.IsLetterOrDigit(c) && c is not ('_' or '$') &&
                (_position == contentStart || c <= '\u007f' ||
                 char.GetUnicodeCategory(c) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or
                     UnicodeCategory.ConnectorPunctuation)))
                break;

            sb.Append(c);
            _position++;
            _column++;
        }

        string text = sb.ToString();

        if (!isAt && Keywords.TryGetValue(text, out var keyword))
            return new Token(keyword, text, start);

        return new Token(TokenKind.Identifier, text, start);
    }

    private Token ReadOperator(SourceLocation start)
    {
        char c = Peek();
        _position++;
        _column++;

        return c switch
        {
            '(' => new Token(TokenKind.OpenParen, "(", start),
            ')' => new Token(TokenKind.CloseParen, ")", start),
            '{' => new Token(TokenKind.OpenBrace, "{", start),
            '}' => new Token(TokenKind.CloseBrace, "}", start),
            '[' => new Token(TokenKind.OpenBracket, "[", start),
            ']' => new Token(TokenKind.CloseBracket, "]", start),
            ';' => new Token(TokenKind.Semicolon, ";", start),
            ':' => new Token(TokenKind.Colon, ":", start),
            ',' => new Token(TokenKind.Comma, ",", start),
            '.' => Peek() == '.' && Peek(1) == '.'
                ? AdvanceAnd(TokenKind.DotDotDot, "...")
                : new Token(TokenKind.Dot, ".", start),
            '~' => new Token(TokenKind.Tilde, "~", start),
            '#' => new Token(TokenKind.Hash, "#", start),
            '?' => Peek() switch
            {
                '.' when Peek(1) is not (>= '0' and <= '9') => AdvanceAnd(TokenKind.QuestionDot, "?."),
                '?' => Peek(1) == '='
                    ? AdvanceAnd(TokenKind.QuestionQuestionEquals, "??=")
                    : AdvanceAnd(TokenKind.QuestionQuestion, "??"),
                _ => new Token(TokenKind.Question, "?", start)
            },
            '+' => Peek() switch
            {
                '+' => AdvanceAnd(TokenKind.PlusPlus, "++"),
                '=' => AdvanceAnd(TokenKind.PlusEquals, "+="),
                _ => new Token(TokenKind.Plus, "+", start)
            },
            '-' => Peek() switch
            {
                '>' => AdvanceAnd(TokenKind.Arrow, "->"),
                '-' => AdvanceAnd(TokenKind.MinusMinus, "--"),
                '=' => AdvanceAnd(TokenKind.MinusEquals, "-="),
                _ => new Token(TokenKind.Minus, "-", start)
            },
            '*' => Peek() switch
            {
                '=' => AdvanceAnd(TokenKind.StarEquals, "*="),
                '*' => Peek(1) switch
                {
                    '=' => AdvanceAnd(TokenKind.StarStarEquals, "**="),
                    _ => AdvanceAnd(TokenKind.StarStar, "**")
                },
                _ => new Token(TokenKind.Star, "*", start)
            },
            '/' => Peek() switch
            {
                '=' => AdvanceAnd(TokenKind.SlashEquals, "/="),
                _ => new Token(TokenKind.Slash, "/", start)
            },
            '%' => Peek() switch
            {
                '=' => AdvanceAnd(TokenKind.PercentEquals, "%="),
                _ => new Token(TokenKind.Percent, "%", start)
            },
            '&' => Peek() switch
            {
                '&' => Peek(1) == '='
                    ? AdvanceAnd(TokenKind.AmpersandAmpersandEquals, "&&=")
                    : AdvanceAnd(TokenKind.AmpersandAmpersand, "&&"),
                '=' => AdvanceAnd(TokenKind.AmpersandEquals, "&="),
                _ => new Token(TokenKind.Ampersand, "&", start)
            },
            '|' => Peek() switch
            {
                '|' => Peek(1) == '='
                    ? AdvanceAnd(TokenKind.PipePipeEquals, "||=")
                    : AdvanceAnd(TokenKind.PipePipe, "||"),
                '=' => AdvanceAnd(TokenKind.PipeEquals, "|="),
                _ => new Token(TokenKind.Pipe, "|", start)
            },
            '^' => Peek() switch
            {
                '=' => AdvanceAnd(TokenKind.CaretEquals, "^="),
                _ => new Token(TokenKind.Caret, "^", start)
            },
            '=' => Peek() switch
            {
                '=' => Peek(1) switch
                {
                    '=' => AdvanceAnd(TripleEqualsAnd(), "==="),
                    _ => AdvanceAnd(TokenKind.DoubleEquals, "==")
                },
                '>' => AdvanceAnd(TokenKind.FatArrow, "=>"),
                _ => new Token(TokenKind.Equals, "=", start)
            },
            '!' => Peek() switch
            {
                '=' => Peek(1) switch
                {
                    '=' => AdvanceAnd(TokenKind.StrictNotEquals, "!=="),
                    _ => AdvanceAnd(TokenKind.NotEquals, "!=")
                },
                _ => new Token(TokenKind.Bang, "!", start)
            },
            '<' => Peek() switch
            {
                '=' => AdvanceAnd(TokenKind.LessOrEqual, "<="),
                '<' => Peek(1) switch
                {
                    '=' => AdvanceAnd(TokenKind.ShiftLeftEquals, "<<="),
                    _ => AdvanceAnd(TokenKind.ShiftLeft, "<<")
                },
                _ => new Token(TokenKind.LessThan, "<", start)
            },
            '>' => Peek() switch
            {
                '=' => AdvanceAnd(TokenKind.GreaterOrEqual, ">="),
                '>' => Peek(1) switch
                {
                    '>' => AdvanceAnd(TokenKind.ShiftRightUnsigned, ">>>"),
                    '=' => AdvanceAnd(TokenKind.ShiftRightEquals, ">>="),
                    _ => AdvanceAnd(TokenKind.ShiftRight, ">>")
                },
                _ => new Token(TokenKind.GreaterThan, ">", start)
            },
            _ => new Token(TokenKind.Error, c.ToString(), start)
        };
    }

    private TokenKind TripleEqualsAnd() => TokenKind.TripleEquals;

    private Token AdvanceAnd(TokenKind kind, string text)
    {
        _position += text.Length - 1;
        _column += text.Length - 1;
        return new Token(kind, text, new SourceLocation(_fileName, _line, _column - text.Length, _position - text.Length));
    }

    private static bool IsLineTerminator(char c) => c is '\n' or '\r' or '\u2028' or '\u2029';

    private static bool IsHorizontalWhitespace(char c) => c == '\uFEFF' || (char.IsWhiteSpace(c) && !IsLineTerminator(c));

    private void ConsumeLineTerminator()
    {
        _position += Peek() == '\r' && Peek(1) == '\n' ? 2 : 1;
        _line++;
        _column = 1;
    }

    private void SkipWhitespace()
    {
        while (_position < _source.Length && IsHorizontalWhitespace(Peek()))
        {
            _position++;
            _column++;
        }
    }

    private void SkipLineComment()
    {
        while (_position < _source.Length && !IsLineTerminator(Peek()))
        {
            _position++;
            _column++;
        }
    }

    private void SkipBlockComment()
    {
        _position += 2;
        _column += 2;
        while (_position < _source.Length - 1)
        {
            if (Peek() == '*' && Peek(1) == '/')
            {
                _position += 2;
                _column += 2;
                return;
            }
            if (IsLineTerminator(Peek()))
            {
                ConsumeLineTerminator();
            }
            else
            {
                _position++;
                _column++;
            }
        }
    }

    private char Peek(int offset = 0)
    {
        int idx = _position + offset;
        return idx < _source.Length ? _source[idx] : '\0';
    }

    private SourceLocation CurrentLocation() =>
        new(_fileName, _line, _column, _position);
}
