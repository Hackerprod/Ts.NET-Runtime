using Xunit;

namespace TypeSharp.Tests;

// RT-11: links are typed with their plain type; only the chain root (a parenthesised chain too) adds `| undefined`.
public sealed class OptionalChainTypingTests
{
    private const string Prelude = """
        class Inner { v: number = 5; z: number | null = null; self(): Inner { return this; } n: Inner | null = null; }
        class A { id: number = 1; tag: string = "a"; }
        class B { id: number = 2; other: number = 3; }
        class Lob { id: number = 7; inner: Inner | null = null; real: Inner = new Inner(); arr: number[] = []; fn: (() => number) | null = null; }
        """;

    private static List<string> Errors(string body) =>
        Rt08Harness.Errors(Prelude + "\nfunction f(l: Lob | null, u: A | B | null, f1: ((x: number) => number) | null): any {\n" + body + "\n}\n");

    [Fact]
    public void LinkTypesArePlainAndTheRootIsNullable()
    {
        Assert.Empty(Errors("""
            const a: number | undefined = l?.real.v;
            const b: number | null | undefined = l?.inner?.z;
            const c: number = l?.real.v ?? 0;
            const d: Inner | undefined = l?.real;
            return [a, b, c, d];
            """));
    }

    [Fact]
    public void AssigningAMultiLinkChainToANonNullableTypeIsAnError()
    {
        var errors = Errors("""
            const q: number = l?.arr.length;
            const r: number = l?.id;
            const s: number = l?.real.self().v;
            const t: Inner = l?.real;
            return 0;
            """);
        Assert.Equal(4, errors.Count);
        Assert.All(errors, e => Assert.Contains("cannot assign", e));
    }

    [Fact]
    public void MultiLinkCallResultsKeepTheirMembers()
    {
        // before: `l?.inner?.self().v` failed with "No member 'v' on type 'void'"
        Assert.Empty(Errors("""
            const t = l?.inner?.self().v;
            const u: number | undefined = t;
            return u;
            """));
        var errors = Errors("""
            const t = l?.inner?.self().v;
            const bad: number = t;
            return bad;
            """);
        Assert.Single(errors);
    }

    [Fact]
    public void NullableFieldThroughAChainIsNullOrUndefined()
    {
        Assert.Empty(Errors("const x: Inner | null | undefined = l?.inner; return x;"));
        Assert.Single(Errors("const x: Inner = l?.inner; return x;"));
        Assert.Empty(Errors("const x: Inner | null = l?.inner; return x;")); // `T | null` accepts the nullable carrier
    }

    [Fact]
    public void NonNullAssertionStripsTheUndefinedOfTheChainResult()
    {
        // TypeScript parity: `l?.real.v!` is `number`, though at run time it is still undefined for a null `l`.
        Assert.Empty(Errors("const x: number = l?.real.v!; return x;"));
        Assert.Empty(Errors("const x: number = l?.inner!.v ?? 0; return x;"));
    }

    [Fact]
    public void ParenthesisedChainIsTypedOnItsOwn()
    {
        Assert.Empty(Errors("const x: number | undefined = (l?.real).v; return x;"));
        Assert.Empty(Errors("const y: number | undefined = (l?.inner)?.v; return y;"));
    }

    [Fact]
    public void FunctionOrNullTypedCalleeIsTyped()
    {
        Assert.Empty(Errors("const x: number | undefined = f1?.(3); return x;"));
        Assert.Single(Errors("const x: number = f1?.(3); return x;"));
    }

    [Fact]
    public void UnionReceiverChainIsTyped()
    {
        Assert.Empty(Errors("const x: number | undefined = u?.id; return x;"));
        Assert.Single(Errors("const x: number = u?.id; return x;"));
    }

    // A parse error stops compilation before binding, so the build reports the parse error alone.
    private static async Task<string[]> BuildErrors(string body)
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Rt08Harness.Run<string>(Prelude + "\nexport function main(l: Lob | null): string {\n" + body + "\nreturn \"\";\n}\n"));
        return failure.Message.Split('\n').Where(line => line.Contains("error:")).ToArray();
    }

    [Theory]
    [InlineData("l?.id = 2;")]
    [InlineData("l?.id += 2;")]
    [InlineData("l?.id++;")]
    [InlineData("++l?.id;")]
    [InlineData("[l?.id] = [1];")]
    [InlineData("({ p: l?.id } = { p: 1 });")]
    [InlineData("l?.real.v = 3;")]
    [InlineData("l?.arr[0] = 3;")]
    public async Task AssigningToAChainIsReportedOnceByTheParser(string source)
    {
        var errors = await BuildErrors(source);
        var error = Assert.Single(errors);
        Assert.Contains("The left-hand side of an assignment cannot be an optional chain", error);
    }

    [Fact]
    public async Task NewOnAChainIsReportedOnce()
    {
        var error = Assert.Single(await BuildErrors("const x = new l?.ctor();"));
        Assert.Contains("Invalid optional chain from new expression", error);
    }

    [Fact]
    public void PlainChainsOfPlainMembersAreNotChanged()
    {
        Assert.Empty(Errors("const x: number = l!.real.v; const y: number = l!.arr.length; return x + y;"));
    }
}
