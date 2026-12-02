using System.Linq;
using TypeSharp.Syntax.Diagnostics;
using TypeSharp.Syntax.SyntaxTree;
using Xunit;

namespace TypeSharp.Syntax.Tests;

// RT-41 / RT-19: the lexer decides regex-vs-division from the previous significant token and scans
// regex literals as raw source (quotes, backticks, `//` and `/=` inside them never become tokens).
public sealed class LexerRegexLiteralTests
{
    private static Token[] Lex(string source) => new Lexer(source).Tokenize().ToArray();

    private static TokenKind[] Kinds(string source) => Lex(source).Select(t => t.Kind).ToArray();

    private static RegexLiteralExpressionSyntax ParseRegex(string source, out List<string> errors)
    {
        var parser = new Parser.Parser(new Lexer(source, "r.ts").Tokenize());
        var tree = parser.Parse("r.ts");
        errors = parser.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message).ToList();
        var variable = Assert.IsType<VariableDeclarationSyntax>(tree.Members[0]);
        return Assert.IsType<RegexLiteralExpressionSyntax>(variable.Initializer);
    }

    [Theory]
    [InlineData("/\"[^\"]*\"/g", "\"[^\"]*\"", "g")]
    [InlineData("/\"([^\"]*)\"/g", "\"([^\"]*)\"", "g")]
    [InlineData("/'/", "'", "")]
    [InlineData("/`/", "`", "")]
    [InlineData("/\\//", "\\/", "")]
    [InlineData("/[/]/", "[/]", "")]
    [InlineData("/=+$/", "=+$", "")]
    [InlineData("/=/g", "=", "g")]
    [InlineData("/^\\/api\\/v(\\d+)\\//", "^\\/api\\/v(\\d+)\\/", "")]
    [InlineData("/%[0-9a-f]{2}/gi", "%[0-9a-f]{2}", "gi")]
    [InlineData("/a/dgimsuvy", "a", "dgimsuvy")]
    public void RegexLiteralIsOneToken(string literal, string pattern, string flags)
    {
        var regexTokens = Lex("const r = " + literal + ";").Where(t => t.Kind == TokenKind.TemplateRegex).ToArray();
        var single = Assert.Single(regexTokens);
        Assert.Equal(literal, single.Text);
        Assert.DoesNotContain(TokenKind.Slash, Kinds("const r = " + literal + ";"));

        var node = ParseRegex("const r = " + literal + ";", out var errors);
        Assert.Empty(errors);
        Assert.Equal(pattern, node.Pattern);
        Assert.Equal(flags, node.Flags);
    }

    [Fact]
    public void RegexRangeIsNotZeroWidth()
    {
        var node = ParseRegex("const r = /a+/gi;", out _);
        Assert.Equal(11, node.Range.Start.Column);
        Assert.Equal(16, node.Range.End.Column);
        Assert.Equal(node.Range.Start.Line, node.Range.End.Line);
    }

    [Theory]
    [InlineData("a / b / c")]
    [InlineData("a[0] / 2 / 1")]
    [InlineData("(a) / 2 / 1")]
    [InlineData("f() / 3 / 1")]
    [InlineData("this.x / 2 / 1")]
    [InlineData("o.return / 2 / 1")]
    [InlineData("o.typeof / 2 / 1")]
    [InlineData("x! / 2 / 1")]
    [InlineData("a[0]! / 2 / 1")]
    [InlineData("(a)! / 2 / 1")]
    [InlineData("i++ / 2 / 1")]
    [InlineData("i-- / 2 / 1")]
    [InlineData("1 / 2 / 3")]
    [InlineData("'s' / 2 / 1")]
    [InlineData("`t` / 2 / 1")]
    [InlineData("true / 2 / 1")]
    [InlineData("null / 2 / 1")]
    [InlineData("super.x / 2 / 1")]
    [InlineData("of / 2 / 1")]
    [InlineData("x /* c */ / 2 / 1")]
    public void DivisionStaysDivision(string source)
    {
        var kinds = Kinds("v = " + source + ";");
        Assert.DoesNotContain(TokenKind.TemplateRegex, kinds);
        Assert.Equal(2, kinds.Count(k => k == TokenKind.Slash));
    }

    [Fact]
    public void DivideAssignIsNotARegex()
    {
        Assert.Equal(new[] { TokenKind.Identifier, TokenKind.SlashEquals, TokenKind.IntegerLiteral, TokenKind.EOF },
            Kinds("x /= 2"));
        Assert.Equal(new[] { TokenKind.Identifier, TokenKind.SlashEquals, TokenKind.IntegerLiteral, TokenKind.EOF },
            Kinds("x /=2"));
    }

    [Theory]
    [InlineData("f(/a/)")]
    [InlineData("f(1, /a/)")]
    [InlineData("v = /a/")]
    [InlineData("v = { r: /a/ }")]
    [InlineData("v = x ? /a/ : /b/")]
    [InlineData("v = [/a/]")]
    [InlineData("v = !/a/.test(s)")]
    [InlineData("v = x && /a/")]
    [InlineData("v = x || /a/")]
    [InlineData("v = x ?? /a/")]
    [InlineData("v = () => /a/")]
    [InlineData("v = typeof /a/")]
    [InlineData("v = void /a/")]
    [InlineData("v = x + /a/")]
    [InlineData("v = x in /a/")]
    [InlineData("v = x instanceof /a/")]
    [InlineData("v = (...a) => /a/")]
    [InlineData("function f() { return /a/ }")]
    [InlineData("function f() { throw /a/ }")]
    [InlineData("switch (x) { case /a/: break }")]
    [InlineData("switch (x) { default: /a/.test(x) }")]
    [InlineData("do /a/.test(x); while (y)")]
    [InlineData("if (x) {} else /a/.test(x)")]
    [InlineData("x; /a/.test(x)")]
    [InlineData("/a/.test(x)")]
    public void RegexAfterOperatorsAndOpeners(string source)
    {
        var kinds = Kinds(source);
        Assert.Contains(TokenKind.TemplateRegex, kinds);
        Assert.DoesNotContain(TokenKind.Slash, kinds);
    }

    [Theory]
    [InlineData("if (x) /a/.test(s)")]
    [InlineData("while (x) /a/.test(s)")]
    [InlineData("for (;;) /a/.test(s)")]
    [InlineData("for (const k in o) /a/.test(s)")]
    [InlineData("if (x) !/a/.test(s)")]
    [InlineData("if (f(x)) !/a/.test(s)")]
    public void RegexAfterControlHeadClose(string source)
    {
        var kinds = Kinds(source);
        Assert.Contains(TokenKind.TemplateRegex, kinds);
        Assert.DoesNotContain(TokenKind.Slash, kinds);
    }

    [Fact]
    public void RegexAfterClosingBraceOnTheNextLine()
    {
        var kinds = Kinds("function f() { }\n/a/.test(x)");
        Assert.Contains(TokenKind.TemplateRegex, kinds);
        // A division right after `}` is read as a regex start (statement start) by design.
        Assert.Contains(TokenKind.TemplateRegex, Kinds("{ }\n/a/g.test(x)"));
    }

    [Fact]
    public void NonControlParenFollowedBySlashStaysDivision()
    {
        Assert.DoesNotContain(TokenKind.TemplateRegex, Kinds("v = (if_ + 1) / 2 / 3"));
        Assert.DoesNotContain(TokenKind.TemplateRegex, Kinds("if (x) { y = (a) / 2 / 1 }"));
        Assert.DoesNotContain(TokenKind.TemplateRegex, Kinds("if (x) y = f(a) / 2 / 1"));
        // `!` after a plain `)` is a non-null assertion; after the control `)` it is a prefix operator.
        Assert.DoesNotContain(TokenKind.TemplateRegex, Kinds("v = f(x)! / 2 / 1"));
    }

    // Contextual words: `of` is a keyword token, but only an operand-introducer inside a `for (` head.
    [Fact]
    public void OfIsRegexIntroducerOnlyInsideForHead()
    {
        Assert.Contains(TokenKind.TemplateRegex, Kinds("for (const x of /a/g.exec(s)) { }"));
        Assert.Contains(TokenKind.TemplateRegex, Kinds("for (const x of [/a/]) { }"));
        Assert.DoesNotContain(TokenKind.TemplateRegex, Kinds("const of = 4; v = of / 2 / 1"));
        Assert.DoesNotContain(TokenKind.TemplateRegex, Kinds("f(of / 2 / 1)"));
    }

    [Fact]
    public void YieldAndAwaitAreOperators()
    {
        Assert.Contains(TokenKind.TemplateRegex, Kinds("function* g() { yield /a/ }"));
        Assert.Contains(TokenKind.TemplateRegex, Kinds("async function g() { await /a/ }"));
        Assert.Contains(TokenKind.TemplateRegex, Kinds("v = yield /a/"));
    }

    [Fact]
    public void ContextualWordsAfterDotAreNames()
    {
        foreach (var word in new[] { "return", "yield", "await", "of", "in", "typeof", "default", "new" })
            Assert.DoesNotContain(TokenKind.TemplateRegex, Kinds($"v = o.{word} / 2 / 1"));
        Assert.DoesNotContain(TokenKind.TemplateRegex, Kinds("v = o?.return / 2 / 1"));
    }

    [Fact]
    public void RegexAdjacentToComments()
    {
        Assert.Equal(new[] { TokenKind.Identifier, TokenKind.Equals, TokenKind.TemplateRegex, TokenKind.EOF },
            Kinds("v = /a/ // c / d"));
        Assert.Equal(new[] { TokenKind.Identifier, TokenKind.Equals, TokenKind.TemplateRegex, TokenKind.EOF },
            Kinds("v = /a//* c */"));
        Assert.Equal(new[] { TokenKind.Identifier, TokenKind.Equals, TokenKind.TemplateRegex, TokenKind.EOF },
            Kinds("v = /* c */ /a/"));
    }

    [Fact]
    public void UnterminatedRegexIsStillDiagnosed()
    {
        foreach (var source in new[] { "const v = /abc;", "const v = /abc\n;", "const v = /abc\r\n;" })
        {
            var parser = new Parser.Parser(new Lexer(source, "u.ts").Tokenize());
            parser.Parse("u.ts");
            Assert.True(parser.Diagnostics.Any(d => d.Message == "Unterminated regular expression literal"), source);
        }
    }

    // The lexer can guess division where the parser needs an operand; the token-based fallback
    // must then rebuild the literal, including one opened by `/=`. Tokens are edited by hand
    // (`const v = 1 /=a/;` without the `1`) because no valid source reaches this state.
    [Fact]
    public void ParserFallbackAcceptsSlashEquals()
    {
        var tokens = Lex("const v = 1 /=a/g;").ToList();
        Assert.Equal(TokenKind.SlashEquals, tokens[4].Kind);
        tokens.RemoveAt(3);
        var parser = new Parser.Parser(tokens);
        var tree = parser.Parse("f.ts");
        Assert.Empty(parser.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        var regex = Assert.IsType<RegexLiteralExpressionSyntax>(Assert.IsType<VariableDeclarationSyntax>(tree.Members[0]).Initializer);
        Assert.Equal("=a", regex.Pattern);
        Assert.Equal("g", regex.Flags);
    }

    [Fact]
    public void ParserFallbackStillAcceptsSlash()
    {
        var tokens = Lex("const v = 1 /a/g;").ToList();
        tokens.RemoveAt(3);
        var parser = new Parser.Parser(tokens);
        var tree = parser.Parse("f.ts");
        Assert.Empty(parser.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        var regex = Assert.IsType<RegexLiteralExpressionSyntax>(Assert.IsType<VariableDeclarationSyntax>(tree.Members[0]).Initializer);
        Assert.Equal("a", regex.Pattern);
    }

    [Fact]
    public void TemplateSubstitutionKeepsItsOwnRegexScan()
    {
        var kinds = Kinds("v = `${/a/.test(s)} ${6 / 3}`;");
        Assert.Contains(TokenKind.TemplateLiteral, kinds);
        Assert.DoesNotContain(TokenKind.Slash, kinds);
    }

    [Fact]
    public void ManyRegexesInOneFile()
    {
        var source = string.Concat(Enumerable.Range(0, 2000).Select(i => $"v{i} = /\"a{i}\"/g.test(s);\n"));
        Assert.Equal(2000, Kinds(source).Count(k => k == TokenKind.TemplateRegex));
    }
}
