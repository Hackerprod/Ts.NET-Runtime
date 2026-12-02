using TypeSharp.Hosting;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-55 stage 3a: reading a member or element of null/undefined is a catchable script TypeError (V8 wording),
// controlled by TypeSharpRuntimeBuilder.ThrowOnNullishMemberRead (ON by default). Stores are stage 1, calls and
// delete stage 2; typed-receiver calls and getters are covered by NullishReceiverGuardTests.
public sealed class NullishReadTests
{
    private static Task<string> Text(string body, bool strict = true) =>
        Rt08Harness.Run<string>("export function main(): string { " + body + " }", strict);

    // Evaluates `expr` inside a try block and returns "name:message" of what it threw, or "ok:<value>".
    private static Task<string> Caught(string prelude, string expr, bool strict = true) => Text(
        prelude + " try { return \"ok:\" + String(" + expr + "); } catch (e: any) { return e.name + \":\" + e.message; }", strict);

    [Theory]
    [InlineData("const o: any = undefined;", "o.x", "TypeError:Cannot read properties of undefined (reading 'x')")]
    [InlineData("const o: any = null;", "o.x", "TypeError:Cannot read properties of null (reading 'x')")]
    [InlineData("const o: any = undefined;", "o[\"k\"]", "TypeError:Cannot read properties of undefined (reading 'k')")]
    [InlineData("const o: any = null;", "o[\"k\"]", "TypeError:Cannot read properties of null (reading 'k')")]
    [InlineData("const o: any = undefined;", "o[3]", "TypeError:Cannot read properties of undefined (reading '3')")]
    [InlineData("const o: any = [1];", "o[1].x", "TypeError:Cannot read properties of undefined (reading 'x')")]
    [InlineData("const o: any = { a: 1 };", "o.missing.y", "TypeError:Cannot read properties of undefined (reading 'y')")]
    [InlineData("const o: any = { a: 1 };", "o.missing.y.z", "TypeError:Cannot read properties of undefined (reading 'y')")]
    [InlineData("const o: any = { a: null };", "o.a.b", "TypeError:Cannot read properties of null (reading 'b')")]
    [InlineData("const o: any = undefined;", "typeof o.x", "TypeError:Cannot read properties of undefined (reading 'x')")]
    public async Task ReadOfNullishThrows(string prelude, string expr, string expected) =>
        Assert.Equal(expected, await Caught(prelude, expr));

    [Theory]
    [InlineData("undefined[{}]", "TypeError:Cannot read properties of undefined (reading '[object Object]')")]
    [InlineData("undefined[[1, 2]]", "TypeError:Cannot read properties of undefined (reading '1,2')")]
    [InlineData("undefined[1.5]", "TypeError:Cannot read properties of undefined (reading '1.5')")]
    [InlineData("undefined[null]", "TypeError:Cannot read properties of undefined (reading 'null')")]
    [InlineData("undefined[true]", "TypeError:Cannot read properties of undefined (reading 'true')")]
    public async Task KeyTextNeverLeaksClrTypeNames(string expr, string expected) =>
        Assert.Equal(expected, await Caught("const u: any = undefined; const o: any = {};", expr.Replace("undefined[", "u[")));

    [Fact]
    public async Task RecordAbsentRowReadThrows() =>
        Assert.Equal("TypeError:Cannot read properties of undefined (reading 'z')", await Caught(
            "const r: Record<string, Record<string, number>> = {};", "r[\"q\"][\"z\"]"));

    [Fact]
    public async Task JsonNullFieldReadThrowsAndGuardsStayQuiet()
    {
        Assert.Equal("TypeError:Cannot read properties of null (reading 'length')", await Caught(
            "const row: any = JSON.parse('{\"name\":null}');", "row.name.length"));
        Assert.Equal("ok:0", await Caught("const row: any = JSON.parse('{\"name\":null}');", "row.name?.length ?? 0"));
        Assert.Equal("ok:0", await Caught("const row: any = JSON.parse('{\"name\":null}');", "row.name == null ? 0 : row.name.length"));
    }

    [Theory]
    [InlineData("o.x += 1;")]
    [InlineData("o.x++;")]
    [InlineData("++o.x;")]
    [InlineData("o.x ??= 1;")]
    [InlineData("o.x ||= 1;")]
    [InlineData("o[\"x\"] += 1;")]
    public async Task CompoundAndIncrementReadFirst(string statement) =>
        Assert.Equal("TypeError:Cannot read properties of null (reading 'x')", await Text(
            "const o: any = null; try { " + statement + " return \"no\"; } catch (e: any) { return e.name + \":\" + e.message; }"));

    [Fact]
    public async Task ThisReadInADetachedMethodThrows() =>
        Assert.Equal("TypeError:Cannot read properties of undefined (reading 'v')", await Text("""
            class C { v: number = 1; m(): number { return this.v; } }
            const c = new C(); const g = c.m;
            try { return "ok:" + g(); } catch (e: any) { return e.name + ":" + e.message; }
            """));

    [Theory]
    [InlineData("const { a } = u;", "TypeError:Cannot read properties of undefined (reading 'a')")]
    [InlineData("const { a } = n;", "TypeError:Cannot read properties of null (reading 'a')")]
    [InlineData("const { a = 5 } = n;", "TypeError:Cannot read properties of null (reading 'a')")]
    [InlineData("const { a: { b } } = { a: n };", "TypeError:Cannot read properties of null (reading 'b')")]
    [InlineData("const [a] = u;", "TypeError:Cannot read properties of undefined (reading '0')")]
    [InlineData("const [a, b] = n;", "TypeError:Cannot read properties of null (reading '0')")]
    [InlineData("let a: any = 0; ({ a } = u);", "TypeError:Cannot read properties of undefined (reading 'a')")]
    [InlineData("const k = \"q\"; const { [k]: a } = u;", "TypeError:Cannot read properties of undefined (reading 'q')")]
    public async Task DestructuringANullishSourceThrows(string statement, string expected) =>
        Assert.Equal(expected, await Text(
            "const u: any = undefined; const n: any = null; try { " + statement + " return \"no\"; } catch (e: any) { return e.name + \":\" + e.message; }"));

    [Fact]
    public async Task ParameterDestructuringOfNullishThrowsAndDefaultsStillApply()
    {
        const string fn = "function f({ a = 5 }: any = {}): number { return a; } ";
        Assert.Equal("ok:5", await Text(fn + "return \"ok:\" + f();"));
        Assert.Equal("ok:5", await Text(fn + "return \"ok:\" + f({});"));
        Assert.Equal("TypeError:Cannot read properties of null (reading 'a')", await Text(
            fn + "try { return \"ok:\" + f(null); } catch (e: any) { return e.name + \":\" + e.message; }"));
        Assert.Equal("TypeError", await Text(
            "const g = ({ x }: any): number => x; try { return \"ok:\" + g(undefined); } catch (e: any) { return e.name; }"));
    }

    // Rest bindings on a nullish source: a script TypeError in BOTH modes (it used to be an uncatchable host
    // InvalidOperationException). This is the one place where turning the option off still changes behaviour.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestOfANullishSourceThrowsTypeErrorInBothModes(bool strict)
    {
        Assert.Equal("TypeError:Cannot destructure 'null' as it is null.", await Text(
            "const n: any = null; try { const { ...r } = n; return \"no\"; } catch (e: any) { return e.name + \":\" + e.message; }", strict));
        Assert.Equal("TypeError:Cannot destructure 'undefined' as it is undefined.", await Text(
            "const u: any = undefined; try { const { ...r } = u; return \"no\"; } catch (e: any) { return e.name + \":\" + e.message; }", strict));
        Assert.Equal("TypeError:undefined is not iterable (cannot read property Symbol(Symbol.iterator))", await Text(
            "const u: any = undefined; try { const [...r] = u; return \"no\"; } catch (e: any) { return e.name + \":\" + e.message; }", strict));
        Assert.Equal("TypeError:null is not iterable", await Text(
            "const n: any = null; try { const [...r] = n; return \"no\"; } catch (e: any) { return e.name + \":\" + e.message; }", strict));
        Assert.Equal("TypeError", await Text(
            "const n: any = null; try { const [a, ...r] = n; return \"no\"; } catch (e: any) { return e.name; }", strict));
        Assert.Equal("TypeError", await Text(
            "const u: any = undefined; const k = \"q\"; try { const { [k]: v, ...r } = u; return \"no\"; } catch (e: any) { return e.name; }", strict));
        Assert.Equal("TypeError", await Text(
            "const n: any = null; try { const { a, ...r } = n; return \"no\"; } catch (e: any) { return e.name; }", strict));
    }

    [Fact]
    public async Task AsyncAndGeneratorBodiesThrowScriptErrors()
    {
        Assert.Equal("TypeError:Cannot read properties of undefined (reading 'x')", await Text("""
            const o: any = undefined;
            function* gen() { yield 1; yield o.x; }
            const it = gen(); it.next();
            try { it.next(); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));
        Assert.Equal("TypeError:Cannot read properties of undefined (reading 'x')", await Rt08Harness.Run<string>("""
            async function f(o: any): Promise<number> { return o.x; }
            export async function main(): Promise<string> {
                try { await f(undefined); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            }
            """));
    }

    [Fact]
    public async Task UncaughtReadIsATypeSharpScriptException()
    {
        var error = await Assert.ThrowsAsync<TypeSharpScriptException>(() => Rt08Harness.Run<double>(
            "export function main(): number { const o: any = undefined; return o.x; }"));
        Assert.Equal("TypeError", error.ScriptClassName);
        Assert.Contains("Cannot read properties of undefined (reading 'x')", error.Message, StringComparison.Ordinal);
    }

    // Constructs that must never throw (identical in both modes).
    public static IEnumerable<object[]> QuietSnippets() => new[]
    {
        new object[] { "const n: any = undefined; const a = n?.a?.b; return String(a ?? 5);", "5" },
        new object[] { "const n: any = undefined; return String(n?.[0] ?? 3);", "3" },
        new object[] { "const n: any = {}; return String(n.a?.b ?? 4);", "4" },
        new object[] { "const o: any = {}; return String(o.a ? o.a.b : 3);", "3" },
        new object[] { "const o: any = {}; return String(o.a && o.a.b);", "undefined" },
        new object[] { "const o: any = {}; return String(o.a !== undefined && o.a.b);", "false" },
        new object[] { "const o: any = {}; return String(\"x\" in o);", "false" },
        new object[] { "const f: any = undefined; const { a } = f ?? { a: 7 }; return String(a);", "7" },
        new object[] { "const o: any = {}; return String(o.missing === undefined);", "true" },
        new object[] { "const a: number[] = [1]; return String(a[5] === undefined);", "true" },
        new object[] { "const r: Record<string, number> = {}; return String(r[\"q\"] ?? 9);", "9" },
        new object[] { "const x: any = undefined; return String(x == null);", "true" },
        new object[] { "const x: any = undefined; return typeof x;", "undefined" },
        new object[] { "const o: any = { a: { b: 1 } }; return String(o.a?.b);", "1" },
        new object[] { "const o: any = { ...undefined, a: 1 }; return String(o.a);", "1" },
    };

    [Theory]
    [MemberData(nameof(QuietSnippets))]
    public async Task QuietConstructsStayQuietInBothModes(string body, string expected)
    {
        Assert.Equal(expected, await Text(body, strict: true));
        Assert.Equal(expected, await Text(body, strict: false));
    }

    [Theory]
    [InlineData("const o: any = undefined; return String(o.x);", "null")]
    [InlineData("const o: any = null; return String(o.x);", "null")]
    [InlineData("const o: any = {}; return String(o.a.b);", "null")]
    [InlineData("const u: any = undefined; const { a } = u; return String(a);", "null")]
    [InlineData("const u: any = undefined; const [a] = u; return String(a);", "null")]
    [InlineData("const u: any = undefined; const { a = 5 } = u; return String(a);", "null")]
    public async Task LenientOptionRestoresTheOldNullReads(string body, string expected) =>
        Assert.Equal(expected, await Text(body, strict: false));

    [Fact]
    public async Task LenientOptionKeepsStoresCallsAndNullIndexAsTypeErrors()
    {
        Assert.Equal("TypeError", await Text("const o: any = undefined; try { o.x = 1; return \"no\"; } catch (e: any) { return e.name; }", strict: false));
        Assert.Equal("TypeError", await Text("const o: any = undefined; try { o.m(); return \"no\"; } catch (e: any) { return e.name; }", strict: false));
        Assert.Equal("TypeError", await Text("const o: any = null; try { return String(o[\"k\"]); } catch (e: any) { return e.name; }", strict: false));
    }

    [Fact]
    public async Task OptionIsPerRuntimeAndSnapshottedAtBuild()
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt55s3-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"),
                "export function main(): string { const o: any = undefined; try { return \"v:\" + String(o.x); } catch (e: any) { return e.name; } }");
            var builder = new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName).ThrowOnNullishMemberRead(false);
            await using var lenient = await builder.BuildAsync();
            builder.ThrowOnNullishMemberRead(true);
            await using var strict = await builder.BuildAsync();
            builder.ThrowOnNullishMemberRead(false); // must not flip the runtime built just before
            await using var strictAgain = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName).BuildAsync();

            var results = await Task.WhenAll(Enumerable.Range(0, 64).Select(i => Task.Run(() =>
            {
                var runtime = (i % 3) switch { 0 => lenient, 1 => strict, _ => strictAgain };
                return (i % 3, runtime.InvokeAsync<string>("app", "main").GetAwaiter().GetResult());
            })));
            foreach (var (kind, text) in results)
                Assert.Equal(kind == 0 ? "v:null" : "TypeError", text);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
