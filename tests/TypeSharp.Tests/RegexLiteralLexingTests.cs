using Xunit;

namespace TypeSharp.Tests;

// RT-41 / RT-19: regex literals containing quotes, backticks, `//` and `/=` lex as regexes,
// and divisions are still divisions.
public sealed class RegexLiteralLexingTests
{
    private static Task<double> Num(string body) => Rt08Harness.Run<double>("export function main(): number { " + body + " }");

    [Fact]
    public async Task DoubleQuoteInsideRegex() =>
        Assert.Equal(4, await Num("""const m = /"[^"]*"/.exec('say "hi" now'); return m![0].length;"""));

    [Fact]
    public async Task CapturingQuotedRegexWithGlobalFlag() =>
        Assert.Equal(8, await Num("""return 'a "b" c "d"'.replace(/"([^"]*)"/g, "$1").length + 'x'.split(/"/).length;"""));

    [Fact]
    public async Task SingleQuoteInsideRegex() =>
        Assert.Equal(1, await Num("""return /'/.test("it's") ? 1 : 0;"""));

    [Fact]
    public async Task BacktickInsideRegex() =>
        Assert.Equal(1, await Num("return /`/.test('a`b') ? 1 : 0;"));

    [Fact]
    public async Task EscapedSlashIsNotALineComment() =>
        Assert.Equal(2, await Num("""return 'a/b'.split(/\//).length;"""));

    [Fact]
    public async Task SlashInsideCharacterClass() =>
        Assert.Equal(2, await Num("""return 'a/b'.split(/[/]/).length;"""));

    [Fact]
    public async Task ApiPathRegex() =>
        Assert.Equal(42, await Num("""const m = /^\/api\/v(\d+)\//.exec("/api/v42/users"); return m === null ? -1 : parseInt(m[1]);"""));

    [Fact]
    public async Task PercentEscapeRegexWithFlags() =>
        Assert.Equal(2, await Num("""return "a%2Fb%3a".split(/%[0-9a-f]{2}/gi).length - 1;"""));

    [Fact]
    public async Task RegexStartingWithEquals() =>
        Assert.Equal(3, await Num("""return 'abc==='.replace(/=+$/, '').length;"""));

    [Fact]
    public async Task EqualsOnlyRegexWithGlobalFlag() =>
        Assert.Equal(3, await Num("""return 'a=b'.replace(/=/g, '-').length;"""));

    [Fact]
    public async Task ChainedDivision() =>
        Assert.Equal(2, await Num("const a = 8; const b = 2; const c = 2; return a / b / c;"));

    [Fact]
    public async Task DivideAssign() =>
        Assert.Equal(4, await Num("let x = 8; x /= 2; return x;"));

    [Fact]
    public async Task DivisionAfterIndexCallParenAndMember() =>
        Assert.Equal(1, await Num("""
            const a = [8]; const o = { v: 4 };
            function f(): number { return 2; }
            return a[0] / 2 / 4 + (o.v) / 2 / 2 - f() / 2 / 1 + o.v / 2 / 2 - 1;
            """));

    [Fact]
    public async Task RegexInArrowAndReturnAndObjectLiteral() =>
        Assert.Equal(116, await Num("""
            const t = (s: string) => /a"b/.test(s);
            function u(s: string): boolean { return /x'y/.test(s); }
            const o = { r: /a`b/, d: 6 / 3 };
            return (t('a"b') ? 100 : 0) + (u("x'y") ? 10 : 0) + (o.r.test('a`b') ? 1 : 0) + o.d * 2 + 1;
            """));

    [Fact]
    public async Task NegatedRegexTestAndControlHeadRegex() =>
        Assert.Equal(11, await Num("""
            const s = "abc"; let n = 0;
            if (s) /b/.test(s) ? n += 1 : n += 0;
            if (s) n += !/z/.test(s) ? 10 : 0;
            return n;
            """));

    [Fact]
    public async Task RegexAndDivisionInsideTemplateSubstitution() =>
        Assert.Equal("true2", await Rt08Harness.Run<string>("""export function main(): string { const s = "a"; return `${/a/.test(s)}${6 / 3}`; }"""));

    [Fact]
    public async Task RegexAfterBraceOnNextLine() =>
        Assert.Equal(1, await Num("""
            let n = 0;
            function f() { n = 0; }
            /a/.test("a") ? n = 1 : n = 0;
            return n;
            """));

    [Fact]
    public async Task ForOfOverRegexResults() =>
        Assert.Equal(2, await Num("""
            let n = 0;
            for (const part of "a,b".split(/,/)) n += 1;
            return n;
            """));

    [Fact]
    public void BadRegexReportsDiagnosticWithRange()
    {
        var errors = Rt08Harness.Errors("const v = /abc;");
        Assert.Contains("Unterminated regular expression literal", errors);
    }
}
