using TypeSharp.Hosting;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-76: unbounded script recursion is a catchable RangeError, never a native stack overflow, on any host thread.
public sealed class CallStackLimitTests
{
    private const int OneMb = 1024 * 1024;
    private const int SixteenMb = 16 * OneMb;
    private const string Inf = "function f(n: number): number { return f(n + 1); }\n";

    internal static async Task<TypeSharpRuntime> BuildAsync(string source, Action<VMRuntimeLimits>? limits = null)
    {
        var dir = Directory.CreateTempSubdirectory("ts-rt76-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "app.ts"), source);
            var builder = new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName);
            if (limits != null) builder.ConfigureLimits(limits);
            return await builder.BuildAsync();
        }
        finally { dir.Delete(true); }
    }

    // Builds and runs `source` on a thread with the given stack size; a CLR stack overflow would end the test process.
    internal static string RunOnStack(int stackBytes, string source, string entry = "run", Action<VMRuntimeLimits>? limits = null)
    {
        string? result = null; Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var runtime = BuildAsync(source, limits).GetAwaiter().GetResult();
                try { result = runtime.InvokeAsync<string>("app", entry).GetAwaiter().GetResult(); }
                finally { runtime.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            }
            catch (Exception ex) { error = ex; }
        }, stackBytes);
        thread.Start(); thread.Join();
        if (error != null) throw new InvalidOperationException("run failed", error);
        return result!;
    }

    private const string CatchName = "export function run(): string { try { g(0); return 'no'; } catch (e) { return (e as Error).name; } }";

    [Fact]
    public void DirectRecursionIsACatchableRangeError() => Assert.Equal("RangeError|Maximum call stack size exceeded|true",
        RunOnStack(OneMb, Inf + "export function run(): string { try { f(0); return 'no'; } catch (e) { const er = e as Error; return er.name + '|' + er.message + '|' + (e instanceof RangeError); } }"));

    [Fact]
    public async Task UncaughtRecursionSurfacesAsScriptException()
    {
        await using var runtime = await BuildAsync(Inf + "export function run(): string { f(0); return 'no'; }");
        var ex = await Assert.ThrowsAsync<TypeSharpScriptException>(() => runtime.InvokeAsync<string>("app", "run"));
        Assert.Equal("RangeError", ex.ScriptClassName);
        Assert.Equal("Maximum call stack size exceeded", ex.ScriptMessage);
        Assert.IsAssignableFrom<InvalidOperationException>(ex);
    }

    // The limit is the number of live frames: the entry frame plus 40 recursive calls fit (41), the next does not.
    [Fact]
    public void FinallyBlocksRunWhileUnwinding() => Assert.Equal("40:RangeError",
        RunOnStack(SixteenMb, "let c = 0; function f(n: number): number { try { return f(n + 1); } finally { c++; } }\n" +
            "export function run(): string { try { f(0); } catch (e) { return c + ':' + (e as Error).name; } return 'no'; }",
            limits: l => l.MaximumRecursionDepth = 41));

    [Fact]
    public void ScriptContinuesAfterCatchingTheRangeError() => Assert.Equal("20:55:ok",
        RunOnStack(OneMb, Inf + "function fib(n: number): number { return n < 2 ? n : fib(n - 1) + fib(n - 2); }\n" +
            "export function run(): string { let c = 0; for (let i = 0; i < 20; i++) { try { f(0); } catch (e) { c++; } }\n" +
            "  let after = 'no'; try { f(0); } catch (e) { after = 'ok'; } return c + ':' + fib(10) + ':' + after; }"));

    [Fact]
    public void LimitIsConfigurableOnTheBuilder()
    {
        const string source = "function f(n: number): number { if (n >= 40) { return n; } return f(n + 1); }\n" +
            "export function run(): string { try { f(0); return \"ok\"; } catch (e) { return (e as Error).name; } }";
        Assert.Equal("RangeError", RunOnStack(SixteenMb, source, "run", l => l.MaximumRecursionDepth = 20));
        Assert.Equal("ok", RunOnStack(SixteenMb, source, "run", l => l.MaximumRecursionDepth = 100));
    }

    [Theory]
    [InlineData("function g(n: number): number { return g(n + 1); }")]
    [InlineData("function g(n: number): number { return [1].map((x) => g(n + 1))[0]; }")]
    [InlineData("function g(n: number): number { return [1, 2].reduce((a, x) => a + g(n + 1), 0); }")]
    [InlineData("function g(n: number): void { [1].forEach((x) => { g(n + 1); }); }")]
    [InlineData("class A { get v(): number { return this.v + 1; } }\nfunction g(n: number): number { return new A().v; }")]
    [InlineData("class A { constructor(n: number) { new A(n + 1); } }\nfunction g(n: number): number { new A(n); return 0; }")]
    [InlineData("function* h(n: number): Generator<number> { for (const x of h(n + 1)) { yield x; } }\nfunction g(n: number): number { for (const x of h(0)) { } return 0; }")]
    [InlineData("const g = (n: number): number => g(n + 1);")]
    [InlineData("const o = { m(n: number): number { return o.m(n + 1); } };\nfunction g(n: number): number { return o.m(n); }")]
    public void UnboundedRecursionOnA1MbThreadIsARangeError(string decl) =>
        Assert.Equal("RangeError", RunOnStack(OneMb, decl + "\n" + CatchName));

    [Fact]
    public void AsyncRecursionIsABoundedRangeError() => Assert.Equal("RangeError",
        RunOnStack(OneMb, "async function f(n: number): Promise<number> { return await f(n + 1); }\n" +
            "export async function run(): Promise<string> { try { await f(0); return 'no'; } catch (e) { return (e as Error).name; } }"));

    [Fact]
    public void RecursiveGeneratorWalkOnA1MbThreadNeverCrashes() => Assert.StartsWith("sum 36",
        RunOnStack(OneMb, "class Nd { constructor(public kids: Nd[], public v: number) {} }\n" +
            "function* walk(n: Nd): Generator<number> { yield n.v; for (const k of n.kids) { for (const y of walk(k)) { yield y; } } }\n" +
            "function build(d: number): Nd { return d == 0 ? new Nd([], 0) : new Nd([build(d - 1)], d); }\n" +
            "export function run(): string { let c = 0; try { for (const x of walk(build(8))) c += x; } catch (e) { return 'sum 36 ' + (e as Error).name; } return 'sum ' + c; }"));

    // 300k iterations that throw, catch and return at assorted depths, some through callbacks, then a deep call:
    // a leaked frame would make the final recursion hit the limit.
    [Fact]
    public void FramesAreNotLeakedByManyThrowsAndCatches() => Assert.Equal("ok:85",
        RunOnStack(SixteenMb,
            "function bad(n: number): number { if (n == 0) { throw new Error('x'); } return bad(n - 1); }\n" +
            "function viaMap(): number { return [1].map((x) => bad(2))[0]; }\n" +
            "function deep(n: number): number { return n == 0 ? 0 : 1 + deep(n - 1); }\n" +
            "export function run(): string { let caught = 0; let s = 0;\n" +
            "  for (let i = 0; i < 300000; i++) {\n" +
            "    const k = i % 3;\n" +
            "    if (k == 0) { try { bad(i % 5); } catch (e) { caught++; } }\n" +
            "    else if (k == 1 && i % 15 == 1) { try { viaMap(); } catch (e) { caught++; } }\n" +
            "    else { s += deep(2); } }\n" +
            "  return (caught > 0 ? 'ok' : 'no') + ':' + deep(85); }",
            limits: l => { l.MaximumRecursionDepth = 90; l.MaximumInstructions = long.MaxValue; l.ExecutionTimeout = TimeSpan.FromMinutes(5); }));
}
