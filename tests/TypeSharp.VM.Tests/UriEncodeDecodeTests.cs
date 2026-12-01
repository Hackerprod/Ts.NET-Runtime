using Xunit;
using static TypeSharp.VM.Tests.UriTestHarness;

namespace TypeSharp.VM.Tests;

public sealed class UriEncodeDecodeTests
{
    [Theory]
    [InlineData("a b", "a%20b")]
    [InlineData("a/b?c=d&e", "a%2Fb%3Fc%3Dd%26e")]
    [InlineData("-_.!~*'()", "-_.!~*'()")]
    [InlineData("é", "%C3%A9")]
    [InlineData("€", "%E2%82%AC")]
    [InlineData("\U0001F600", "%F0%9F%98%80")]
    [InlineData("+#", "%2B%23")]
    [InlineData("", "")]
    [InlineData("\u007f\u0080߿ࠀ￿", "%7F%C2%80%DF%BF%E0%A0%80%EF%BF%BF")]
    public void EncodeComponent(string input, string expected) =>
        Assert.Equal(expected, Text("return encodeURIComponent(input);", input));

    [Fact]
    public void EncodeUriKeepsReserved()
    {
        Assert.Equal("http://x/a%20b?q=%C3%A9#h", Text("return encodeURI(input);", "http://x/a b?q=é#h"));
        Assert.Equal("%5B%5D", Text("return encodeURI(input);", "[]"));
        Assert.Equal(";/?:@&=+$,#", Text("return encodeURI(input);", ";/?:@&=+$,#"));
    }

    [Fact]
    public void EncodeLoneSurrogateIsUriError()
    {
        foreach (var input in new[] { "\uD800", "\uDC00", "a\uD800b", "\uDC00\uD800" })
        {
            Assert.Equal("URIError|URI malformed", Text(Catch("encodeURIComponent(input)"), input));
            Assert.Equal("URIError|URI malformed", Text(Catch("encodeURI(input)"), input));
        }
    }

    [Theory]
    [InlineData("a%20b", "a b")]
    [InlineData("%2F", "/")]
    [InlineData("%2f", "/")]
    [InlineData("%C3%A9", "é")]
    [InlineData("%e2%82%ac", "€")]
    [InlineData("%F0%9F%98%80", "\U0001F600")]
    [InlineData("a+b", "a+b")]
    [InlineData("", "")]
    [InlineData("plain", "plain")]
    public void DecodeComponent(string input, string expected) =>
        Assert.Equal(expected, Text("return decodeURIComponent(input);", input));

    [Theory]
    [InlineData("%")]
    [InlineData("%1")]
    [InlineData("%zz")]
    [InlineData("a%")]
    [InlineData("%E2%82")]
    [InlineData("%E2%82%AC%")]
    [InlineData("%C0%80")]
    [InlineData("%C1%BF")]
    [InlineData("%E0%80%80")]
    [InlineData("%F0%80%80%80")]
    [InlineData("%ED%A0%80")]
    [InlineData("%80")]
    [InlineData("%FF")]
    [InlineData("%F8%80%80%80%80")]
    [InlineData("%F4%90%80%80")]
    [InlineData("%C3(")]
    [InlineData("%C3%28")]
    public void DecodeMalformedIsUriError(string input)
    {
        Assert.Equal("URIError|URI malformed", Text(Catch("decodeURIComponent(input)"), input));
        Assert.Equal("URIError|URI malformed", Text(Catch("decodeURI(input)"), input));
    }

    [Fact]
    public void DecodeUriKeepsReservedAndOriginalHexCase()
    {
        Assert.Equal("%2FA%3B%23", Text("return decodeURI(input);", "%2F%41%3B%23"));
        Assert.Equal("%2fA", Text("return decodeURI(input);", "%2f%41"));
        Assert.Equal("€", Text("return decodeURI(input);", "%E2%82%AC"));
    }

    [Fact]
    public void RoundTripCodePoints()
    {
        var sb = new System.Text.StringBuilder();
        for (int cp = 0; cp <= 0x10FFFF; cp += 0x10)
            if (cp < 0xD800 || cp > 0xDFFF) sb.Append(char.ConvertFromUtf32(cp));
        foreach (int cp in new[] { 0x7f, 0x80, 0x7ff, 0x800, 0xffff, 0x10000, 0x10ffff })
            sb.Append(char.ConvertFromUtf32(cp));
        string all = sb.ToString();
        Assert.Equal(all, Text("return decodeURIComponent(encodeURIComponent(input));", all));
    }

    [Fact]
    public void CoercesNonStrings()
    {
        Assert.Equal("undefined", Run("return encodeURIComponent(undefined);"));
        Assert.Equal("null", Run("return encodeURIComponent(null);"));
        Assert.Equal("12.5", Run("return encodeURIComponent(12.5);"));
        Assert.Equal("true", Run("return encodeURIComponent(true);"));
        Assert.Equal("undefined", Run("return encodeURIComponent();"));
    }

    [Fact]
    public void UserDeclarationsShadowBuiltins()
    {
        Assert.Equal("mine", Program("function encodeURIComponent(s: string): string { return 'mine'; } function main(): any { return encodeURIComponent('a b'); }"));
        Assert.Equal("mine2", Program("function decodeURIComponent(s: string): string { return 'mine2'; } function main(): any { return decodeURIComponent('%41'); }"));
    }

    [Fact]
    public void UserDeclarationsShadowEncodeUriAndDecodeUri()
    {
        Assert.Equal("m1", Program("function encodeURI(s: string): string { return 'm1'; } function main(): any { return encodeURI('a b'); }"));
        Assert.Equal("m2", Program("function decodeURI(s: string): string { return 'm2'; } function main(): any { return decodeURI('%41'); }"));
    }

    [Fact]
    public void UserClassNamedUriErrorCompilesVerifiesAndRuns() =>
        Assert.Equal("mine", Program("class URIError { tag: string; constructor() { this.tag = 'mine'; } } function main(): any { return new URIError().tag; }"));

    [Fact]
    public void UriErrorConstructsWithNameAndMessage() =>
        Assert.Equal("URIError|x", Run("const e: any = new URIError('x'); return e.name + '|' + e.message;"));

    [Fact]
    public void LargeInputIsLinear()
    {
        string big = new string('a', 2_000_000) + " ";
        Assert.Equal("2000003", Text("return '' + encodeURIComponent(input).length;", big));
    }
}
