using System.Linq;
using Xunit;

namespace TypeSharp.Syntax.Tests;

// RT-41b: `??=`, `&&=`, `||=` are single tokens; `??`, `&&`, `||`, `& =` stay as before.
public sealed class LexerLogicalAssignmentTests
{
    private static TokenKind[] Kinds(string source) => new Lexer(source).Tokenize().Select(t => t.Kind).ToArray();

    [Theory]
    [InlineData("x ??= y", TokenKind.QuestionQuestionEquals)]
    [InlineData("x &&= y", TokenKind.AmpersandAmpersandEquals)]
    [InlineData("x ||= y", TokenKind.PipePipeEquals)]
    [InlineData("x??=y", TokenKind.QuestionQuestionEquals)]
    public void LogicalAssignmentIsOneToken(string source, TokenKind expected) =>
        Assert.Equal(new[] { TokenKind.Identifier, expected, TokenKind.Identifier, TokenKind.EOF }, Kinds(source));

    [Theory]
    [InlineData("x ?? y", TokenKind.QuestionQuestion)]
    [InlineData("x && y", TokenKind.AmpersandAmpersand)]
    [InlineData("x || y", TokenKind.PipePipe)]
    public void PlainOperatorsAreUnchanged(string source, TokenKind expected) =>
        Assert.Equal(new[] { TokenKind.Identifier, expected, TokenKind.Identifier, TokenKind.EOF }, Kinds(source));

    [Fact]
    public void NeighbouringOperatorsAreUnchanged()
    {
        Assert.Equal(new[] { TokenKind.Identifier, TokenKind.AmpersandEquals, TokenKind.Identifier, TokenKind.EOF }, Kinds("x &= y"));
        Assert.Equal(new[] { TokenKind.Identifier, TokenKind.PipeEquals, TokenKind.Identifier, TokenKind.EOF }, Kinds("x |= y"));
        Assert.Equal(new[] { TokenKind.Identifier, TokenKind.QuestionDot, TokenKind.Identifier, TokenKind.EOF }, Kinds("x?.y"));
    }

    [Fact]
    public void LogicalAssignmentParsesAsAssignment()
    {
        var parser = new Parser.Parser(new Lexer("x ??= 1; y ||= 2; z &&= 3;", "l.ts").Tokenize());
        parser.Parse("l.ts");
        Assert.Empty(parser.Diagnostics);
    }
}
