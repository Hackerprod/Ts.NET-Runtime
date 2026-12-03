using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-61: nullish and non-iterable sources in array spread, call spread, for...of and array rest throw a catchable
// script TypeError (both ThrowOnNullishMemberRead modes); strings (by code point), Set, Map and generators iterate
// in spread and rest; `"x" in <nullish or primitive>` is a TypeError. for...of over a generator is lazy since
// RT-52 (LazyForOfTests); until then it was a clear, catchable error. Messages have no source text (V8 prints `x is not iterable`).
public sealed class IterationNullishTests
{
    public static IEnumerable<object[]> Modes() => [[true], [false]];

    private static Task<string> Run(string source, bool throwOnNullish = true) =>
        Rt08Harness.Run<string>("""
            function* gen(): any { yield 1; yield 2; yield 3; }
            function sum(a: number, b: number, c: number): number { return a + b + c; }

            """ + source, throwOnNullish);

    private static string Catching(string statement) =>
        "export function main(): string { try { " + statement + " return \"no error\"; } catch (e: any) { return e.name + \":\" + e.message; } }";

    // ---- spread / call spread / for-of / rest of nullish and non-iterables ----

    public static IEnumerable<object[]> Sources() =>
    [
        ["null", "null is not iterable"],
        ["undefined", "undefined is not iterable (cannot read property Symbol(Symbol.iterator))"],
        ["5", "number 5 is not iterable (cannot read property Symbol(Symbol.iterator))"],
        ["2.5", "number 2.5 is not iterable (cannot read property Symbol(Symbol.iterator))"],
        ["true", "boolean true is not iterable (cannot read property Symbol(Symbol.iterator))"],
        ["10n", "bigint 10 is not iterable (cannot read property Symbol(Symbol.iterator))"],
        ["{}", "object is not iterable (cannot read property Symbol(Symbol.iterator))"],
        ["{ a: 1 }", "object is not iterable (cannot read property Symbol(Symbol.iterator))"],
    ];

    public static IEnumerable<object[]> SourcesAndModes() =>
        Sources().SelectMany(s => new[] { true, false }.Select(m => new[] { s[0], s[1], (object)m }));

    [Theory]
    [MemberData(nameof(SourcesAndModes))]
    public async Task ArraySpreadThrowsACatchableTypeError(string source, string message, bool mode)
    {
        Assert.Equal("TypeError:" + message, await Run(Catching($"const x: any = {source}; const a = [...x];"), mode));
    }

    [Theory]
    [MemberData(nameof(SourcesAndModes))]
    public async Task CallSpreadThrowsACatchableTypeError(string source, string message, bool mode)
    {
        Assert.Equal("TypeError:" + message, await Run(Catching($"const x: any = {source}; sum(...x);"), mode));
    }

    [Theory]
    [MemberData(nameof(SourcesAndModes))]
    public async Task ForOfThrowsACatchableTypeError(string source, string message, bool mode)
    {
        Assert.Equal("TypeError:" + message, await Run(Catching($"const x: any = {source}; for (const y of x) {{ return \"body\"; }}"), mode));
    }

    [Theory]
    [MemberData(nameof(SourcesAndModes))]
    public async Task ArrayRestThrowsACatchableTypeError(string source, string message, bool mode)
    {
        Assert.Equal("TypeError:" + message, await Run(Catching($"const x: any = {source}; const [...r] = x;"), mode));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("undefined")]
    public async Task ArrayRestWithAnElementBeforeItIsATypeError(string source)
    {
        // The leading element is a plain read of `x[0]`, which fails first, so the text depends on the mode
        // (see "Known limits" in the docs); only the error class is pinned.
        foreach (var mode in new[] { true, false })
            Assert.StartsWith("TypeError:", await Run(Catching($"const x: any = {source}; const [a, ...r] = x;"), mode));
    }

    [Theory]
    [InlineData("null", "null is not iterable")]
    [InlineData("5", "number 5 is not iterable")]
    public async Task UncaughtSurfacesAsAScriptTypeErrorForTheHost(string source, string message)
    {
        foreach (var statement in new[]
                 {
                     $"const x: any = {source}; const a = [...x]; return a.length;",
                     $"const x: any = {source}; return sum(...x);",
                     $"const x: any = {source}; for (const y of x) {{}} return 0;",
                     $"const x: any = {source}; const [...r] = x; return 0;",
                 })
        {
            foreach (var mode in new[] { true, false })
            {
                var ex = await Assert.ThrowsAsync<TypeSharpScriptException>(() =>
                    Rt08Harness.Run<int>("function sum(a: number, b: number, c: number): number { return a + b + c; }\n" +
                        "export function main(): number { " + statement + " }", mode));
                Assert.Equal("TypeError", ex.ScriptClassName);
                Assert.Contains(message, ex.Message, StringComparison.Ordinal);
                Assert.IsAssignableFrom<InvalidOperationException>(ex); // host catches of the old exception type still work
            }
        }
    }

    // ---- what iterates ----

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task StringSetMapAndGeneratorSpread(bool mode)
    {
        Assert.Equal("a|b|c;1|2;1,2;1|2|3;6;3;1|2|3", await Run("""
            export function main(): string {
                const parts: string[] = [];
                parts.push([..."abc"].join("|"));
                parts.push([...new Set([1, 2, 2])].join("|"));
                parts.push([...new Map([[1, 2]])].join(";"));
                parts.push([...gen()].join("|"));
                parts.push(String(sum(...gen())));
                parts.push(String(Math.max(...gen())));
                parts.push([...gen()].join("|"));
                return parts.join(";");
            }
            """, mode));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task StringSpreadAndRestWorkByCodePoint(bool mode)
    {
        // "a" + U+1F600 (surrogate pair) + "b"
        Assert.Equal("3,2,😀", await Run("""
            export function main(): string {
                const s: any = "a😀b";
                const [first, ...rest] = s;
                return [[...s].length, rest.length, rest[0]].join(",");
            }
            """, mode));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task ArrayRestOfStringSetMapAndGenerator(bool mode)
    {
        Assert.Equal("b|c;2|3;1;2|3", await Run("""
            export function main(): string {
                const [s0, ...fromString] = "abc";
                const [...fromSet] = new Set([5, 6]);
                const [m0, ...fromMap] = new Map([[1, 2], [3, 4]]);
                const [g0, ...fromGen] = gen();
                return [fromString.join("|"), fromGen.join("|"), fromMap.length, fromGen.join("|")].join(";");
            }
            """, mode));
    }

    [Fact]
    public async Task GeneratorSpreadEdgeCases()
    {
        Assert.Equal("1|2;boom;;4", await Run("""
            function* withReturn(): any { yield 1; yield 2; return 9; }
            function* thrower(): any { yield 1; throw new Error("boom"); }
            export function main(): string {
                const a = [...withReturn()].join("|");
                let b = "";
                try { [...thrower()]; } catch (e: any) { b = e.message; }
                const spent: any = gen();
                [...spent];
                const c = [...spent].join("|");
                const partial: any = gen();
                partial.next();
                const d = String([...partial].length + 2);
                return [a, b, c, d].join(";");
            }
            """));
    }

    [Fact]
    public async Task InfiniteGeneratorSpreadStopsAtTheExecutionLimit()
    {
        // A low instruction cap keeps this fast (the default 10M instructions take ~17 s); the 60 s wait is a safety net.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Rt08Harness.Run<string>("""
            function* nat(): any { let i = 0; while (true) { yield i; i = i + 1; } }
            export function main(): string { return String([...nat()].length); }
            """, builder => builder.ConfigureLimits(limits => limits.MaximumInstructions = 20_000)).WaitAsync(TimeSpan.FromSeconds(60)));
        Assert.Contains("Execution limit exceeded", ex.Message, StringComparison.Ordinal);
    }

    // ---- for...of over a generator is lazy since RT-52 (was a catchable TypeError, RT-61); see LazyForOfTests ----

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task ForOfOverAGeneratorRunsLazilyAndReturnsFromTheBody(bool mode)
    {
        Assert.Equal("body", await Run(Catching("for (const v of gen()) { return \"body\"; }"), mode));
    }

    // ---- Array.from and the other builtins ----

    [Fact]
    public async Task ArrayFromGeneratorAndNullishPins()
    {
        Assert.Equal("1|2|3;2|4|6;TypeError:Array.from source is null or undefined;TypeError:Array.from source is null or undefined;0;0;0;0",
            await Run("""
            function caught(f: () => string): string { try { return f(); } catch (e: any) { return e.name + ":" + e.message; } }
            export function main(): string {
                const n: any = null;
                const u: any = undefined;
                const five: any = 5;
                const flag: any = true;
                return [
                    Array.from(gen()).join("|"),
                    Array.from(gen(), (x: any) => x * 2).join("|"),
                    caught(() => String(Array.from(n).length)),
                    caught(() => String(Array.from(u).length)),
                    String(new Set(n).size), String(new Map(n).size),
                    String(Array.from(five).length), String(Array.from(flag).length),
                ].join(";");
            }
            """));
    }

    [Fact]
    public async Task NewSetOfANumberStaysATypeError()
    {
        Assert.Equal("TypeError:Set constructor requires an iterable", await Run(Catching("const x: any = 5; new Set(x);")));
    }

    // ---- non-rest destructuring of an any-typed Set or of a generator: known limit (RT-65 stage 2) ----

    [Fact]
    public async Task NonRestDestructuringOfAnAnySetOrGeneratorReadsUndefinedKnownLimit()
    {
        // Pinned as a limit, not a feature: plain elements are index reads, so an any-typed Set or a generator gives
        // undefined for them while the rest element (which iterates) is right. JS: 1,2 / 1,2 / 3. Statically typed
        // Set, Map and string sources iterate (IteratorDestructuringTests).
        Assert.Equal("undefined,undefined;undefined,undefined;2|3;ab", await Run("""
            export function main(): string {
                const s: any = new Set([1, 2]);
                const [a, b] = s;
                const [c, d] = gen();
                const [e, ...r] = gen();
                const [f, g] = "ab";
                return [String(a) + "," + String(b), String(c) + "," + String(d), r.join("|"), f + g].join(";");
            }
            """));
    }

    // ---- `in` ----

    [Theory]
    [InlineData("null", "null")]
    [InlineData("undefined", "undefined")]
    [InlineData("5", "5")]
    [InlineData("true", "true")]
    [InlineData("\"str\"", "str")]
    public async Task InOperatorOnNullishAndPrimitivesIsATypeError(string value, string text)
    {
        foreach (var mode in new[] { true, false })
            Assert.Equal($"TypeError:Cannot use 'in' operator to search for 'x' in {text}",
                await Run(Catching($"const o: any = {value}; \"x\" in o;"), mode));
    }

    [Fact]
    public async Task InOperatorOnObjectsIsUnchanged()
    {
        Assert.Equal("true,false,true,false", await Run("""
            export function main(): string {
                const o: any = { x: 1 };
                const arr: any = [1];
                return ["x" in o, "y" in o, "length" in arr, "5" in arr].join(",");
            }
            """));
    }
}
