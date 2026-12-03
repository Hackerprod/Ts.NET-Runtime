using Xunit;

namespace TypeSharp.Tests;

// RT-63: `[T]` is a one-element tuple, not the array shorthand `T[]`.
public sealed class OneElementTupleTests
{
    [Theory]
    [InlineData("const t: [number] = [1];")]
    [InlineData("let v: [number] = [1]; const w: [number] = v;")]
    [InlineData("function f(a: [number]): [string] { return ['x']; } f([1]);")]
    [InlineData("const t: [number] = [1]; const [a] = t; const n: number = a;")]
    [InlineData("const t: [number] = [1]; const n: number = t.length; const x: number = t[0]; t[0] = 5;")]
    [InlineData("const t: [number] = [1]; const a: number[] = t;")]
    [InlineData("const t: readonly [number] = [1]; const x: number = t[0];")]
    [InlineData("const t: [[number]] = [[1]]; const n: number = t[0][0];")]
    [InlineData("const x: [number][] = [[1], [2]];")]
    [InlineData("const m = new Map<string, [number]>(); m.set('a', [1]);")]
    [InlineData("interface I { a: [number] } const i: I = { a: [1] };")]
    [InlineData("class K { constructor(public p: [number]) {} } new K([1]);")]
    [InlineData("function g<T>(x: [T]): T { return x[0]; } const n = g<number>([1]);")]
    [InlineData("const t = [1] as const; const n: 1 = t[0];")]
    [InlineData("const t: [number] = JSON.parse('[1]');")]
    [InlineData("type D = { k: 'a', v: [number] } | { k: 'b', v: string }; function f(d: D) { if (d.k === 'a') { const n: number = d.v[0]; } } f({ k: 'a', v: [1] });")]
    public void OneElementTupleProgramsCompile(string source) =>
        Assert.Empty(Rt08Harness.Errors(source));

    [Theory]
    [InlineData("function g<T>(x: [T]): T { return x[0]; } const n: number = g([1]);")]
    [InlineData("function g<T>(x: [T]): T { return x[0]; } const s: string = g(['a']);")]
    [InlineData("function g<T>(x: [T][]): T { return x[0][0]; } const n: number = g([[1]]);")]
    [InlineData("function g<T, U>(x: [T, U]): T { return x[0]; } const n: number = g([1, 2]);")]
    [InlineData("class K { g<T>(x: [T]): T { return x[0]; } } const n: number = new K().g([1]);")]
    [InlineData("const g = <T,>(x: [T]): T => x[0]; const n: number = g([1]);")]
    [InlineData("type E<X> = X extends [infer H] ? H : never; const n: E<[number]> = 3;")]
    [InlineData("type E<X> = X extends [infer A, infer B] ? B : never; const s: E<[number, string]> = 'a';")]
    public void GenericAndConditionalPatternsAcceptOneTuples(string source) =>
        Assert.Empty(Rt08Harness.Errors(source));

    [Theory]
    [InlineData("function g<T>(x: [T]): T { return x[0]; } const s: string = g([1]);")]
    [InlineData("function g<T, U>(x: [T, U]): T { return x[0]; } g([1, 'a']);")]
    [InlineData("type E<X> = X extends [infer H] ? H : never; const n: E<[string]> = 3;")]
    public void GenericAndConditionalPatternsStillTypeCheck(string source) =>
        Assert.NotEmpty(Rt08Harness.Errors(source));

    [Theory]
    [InlineData("const t: [number | string] = [1, 2];", "use '(number | string)[]'")]
    [InlineData("const t: [() => number] = [() => 1, () => 2];", "use '(() => number)[]'")]
    public void ArityHintParenthesisesCompoundElements(string source, string hint) =>
        Assert.Contains(Rt08Harness.Errors(source), e => e.Contains(hint));

    [Fact]
    public void ArityHintOmittedForAnonymousAndOptionalElements()
    {
        Assert.DoesNotContain(Rt08Harness.Errors("const t: [{ a: number }] = [{ a: 1 }, { a: 2 }];"), e => e.Contains("for a list") || e.Contains("$anon[]"));
        Assert.DoesNotContain(Rt08Harness.Errors("const t: [number?] = [1, 2];"), e => e.Contains("for a list"));
    }

    [Theory]
    [InlineData("const t: [number] = [1, 2];")]
    [InlineData("const t: [number] = [];")]
    [InlineData("const items: [string] = ['a', 'b'];")]
    [InlineData("function f(a: [number]) {} f([1, 2]);")]
    [InlineData("function f(a: [number]) {} f([]);")]
    [InlineData("interface I { a: [number] } const j: I = { a: [1, 2] };")]
    [InlineData("const y: [number][] = [[1, 2]];")]
    [InlineData("const t: [[number]] = [[1, 2]];")]
    [InlineData("class K { constructor(public p: [number]) {} } new K([1, 2]);")]
    [InlineData("const t: [number] = ['a'];")]
    [InlineData("const t: [number] = [1]; const s: string = t[0];")]
    [InlineData("const xs = [1]; const t: [number] = [...xs];")]
    [InlineData("const t: [number] = [1]; for (const v of t) {}")]
    [InlineData("type D = { k: 'a', v: [number] } | { k: 'b', v: string }; const d: D = { k: 'a', v: [1, 2] };")]
    public void OneElementTupleRejectsOtherLengthsAndTypes(string source) =>
        Assert.NotEmpty(Rt08Harness.Errors(source));

    [Fact]
    public void ArityErrorSuggestsTheArrayForm()
    {
        var errors = Rt08Harness.Errors("const items: [string] = ['a', 'b'];");
        Assert.Contains(errors, e => e.Contains("expected 1, got 2") && e.Contains("use 'string[]' for a list"));
        Assert.DoesNotContain(Rt08Harness.Errors("const t: [string, string] = ['a'];"), e => e.Contains("for a list"));
    }

    [Fact]
    public async Task OneElementTupleValueRunsAndHasTheArrayHostCarrier()
    {
        var tuple = await Rt08Harness.Run<object>("""
            function mk(): [number] { return [41]; }
            export function main(): [number] { const t = mk(); t[0] = t[0] + 1; return t; }
            """);
        var array = await Rt08Harness.Run<object>("""
            export function main(): number[] { return [42]; }
            """);
        Assert.Equal(array.GetType(), tuple.GetType());
        Assert.Equal("421", await Rt08Harness.Run<string>("""
            export function main(): string { const t: [number] = [42]; const [a] = t; return String(a) + t.length; }
            """));
    }
}
