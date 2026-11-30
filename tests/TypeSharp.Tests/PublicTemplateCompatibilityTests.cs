using TypeSharp.Hosting;
using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class PublicTemplateCompatibilityTests
{
    private static string Fixture(string leaf) => Path.Combine(AppContext.BaseDirectory, "Fixtures",
        "PublicTemplateCompatibility", leaf);

    [Fact]
    public void LexerTextValueAndPositionsMatchGenuineLegacyObservations()
    {
        var expected = File.ReadAllLines(Fixture("stock-lexer.tsv"));
        var actual = Directory.EnumerateFiles(Fixture(""), "*.ts").Order(StringComparer.Ordinal).Select(path =>
        {
            string name = Path.GetFileName(path);
            var token = Assert.Single(new Lexer(File.ReadAllText(path), name).Tokenize(),
                token => token.Kind == TokenKind.TemplateLiteral);
            Assert.Equal(name, token.Location.Source);
            var value = Assert.IsType<string>(token.Value);
            return $"{name}\t{token.Location.Line}:{token.Location.Column}:{token.Location.Offset}\t{Units(token.Text)}\t{value.GetType().FullName}\t{Units(value)}";
        });
        Assert.Equal(expected, actual);

        static string Units(string text) => string.Join(",", text.Select(c => (int)c));
    }

    [Fact]
    public void EveryLegacyEnumValueRetainsItsPublicNumericIdentity()
    {
        var baseline = File.ReadAllLines(Fixture("stock-enums.tsv")).Select(line => line.Split('\t')).ToArray();
        Verify(typeof(TokenKind), ["TemplateRegex"]);
        Verify(typeof(Opcode), ["LoadTemplateObject", "LoadTemplateText", "CheckTemplateReceiver", "CallTemplateValue", "CallTemplateMethod"]);

        void Verify(Type type, string[] expectedNewMembers)
        {
            var rows = baseline.Where(row => row[0] == type.Name).ToArray();
            Assert.Equal(Assert.Single(rows, row => row[1] == "@underlying")[2], Enum.GetUnderlyingType(type).FullName);
            var legacy = rows.Where(row => row[1] != "@underlying")
                .ToDictionary(row => row[1], row => int.Parse(row[2]), StringComparer.Ordinal);
            var actual = Enum.GetNames(type).ToDictionary(name => name,
                name => Convert.ToInt32(Enum.Parse(type, name)), StringComparer.Ordinal);
            foreach (var (name, ordinal) in legacy)
            {
                Assert.True(actual.TryGetValue(name, out int observed), $"{type.Name}.{name} no longer exists");
                Assert.True(ordinal == observed, $"{type.Name}.{name} was {ordinal}, now {observed}");
            }
            Assert.Equal(expectedNewMembers.Order(StringComparer.Ordinal), actual.Keys.Except(legacy.Keys).Order(StringComparer.Ordinal));
            Assert.Equal(actual.Count, actual.Values.Distinct().Count());
            Assert.All(expectedNewMembers, name => Assert.True(actual[name] > legacy.Values.Max()));
        }
    }

    [Theory]
    [InlineData("mixed.ts", "a\t`${literal}:2\nb")]
    [InlineData("literal.ts", "A\t")]
    public async Task OrdinaryRuntimeStillUsesStructuredSegments(string fixture, string expected)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture(fixture)).BuildAsync();
        Assert.Equal(expected, Assert.IsType<TsStringValue>(runtime.Invoke("main")).Value);
    }
}
