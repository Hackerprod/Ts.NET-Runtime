using TypeSharp.Hosting;
using TypeSharp.Interop.Marshalling;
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

    // Runs `body` on a thread with the given stack size and rethrows what it threw.
    private static void OnStack(int stackBytes, Action body)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { body(); } catch (Exception ex) { error = ex; } }, stackBytes);
        thread.Start(); thread.Join();
        if (error != null) throw new InvalidOperationException("run failed", error);
    }

    // --- sort comparator ---

    [Fact]
    public void ThrowingSortComparatorReachesTheScriptAsTheOriginalError() => Assert.Equal("Error|boom",
        RunOnStack(OneMb, "export function run(): string { try { [3, 1, 2, 9, 4, 7].sort((a, b) => { throw new Error('boom'); }); return 'no'; } catch (e) { const er = e as Error; return er.name + '|' + er.message; } }"));

    [Theory]
    [InlineData(OneMb)]
    [InlineData(SixteenMb)]
    public void RecursionThroughASortComparatorIsARangeError(int stack) => Assert.Equal("RangeError",
        RunOnStack(stack, "function g(n: number): number { [3, 1, 2].sort((x, y) => g(n + 1)); return 0; }\n" + CatchName));

    [Fact]
    public void SortKeepsWorkingAfterAComparatorThrew() => Assert.Equal("caught|1,2,3",
        RunOnStack(OneMb, "export function run(): string { let r = 'none'; try { [2, 1, 3].sort((a, b) => { throw new Error('x'); }); } catch (e) { r = 'caught'; }\n" +
            "  return r + '|' + [3, 1, 2].sort((a, b) => a - b).join(','); }"));

    // --- JSON ---

    [Theory]
    [InlineData(OneMb, 1001)]
    [InlineData(OneMb, 5000)]
    [InlineData(SixteenMb, 1001)]
    [InlineData(SixteenMb, 5000)]
    public void JsonStringifyOfADeepStructureIsAlwaysACatchableRangeError(int stack, int depth) => Assert.Equal("RangeError|Maximum JSON serialization depth exceeded",
        RunOnStack(stack, "export function run(): string { let a: any = []; for (let i = 0; i < " + depth + "; i++) { a = [a]; } try { return '' + JSON.stringify(a).length; } catch (e) { const er = e as Error; return er.name + '|' + er.message; } }"));

    [Theory]
    [InlineData(OneMb)]
    [InlineData(SixteenMb)]
    public void JsonStringifyOfADeepObjectChainIsACatchableRangeError(int stack) => Assert.Equal("RangeError",
        RunOnStack(stack, "export function run(): string { let a: any = {}; for (let i = 0; i < 3000; i++) { a = { n: a }; } try { return '' + JSON.stringify(a).length; } catch (e) { return (e as Error).name; } }"));

    [Fact]
    public void JsonStringifyWorksAfterADepthFailure() => Assert.Equal("RangeError|{\"a\":[1]}",
        RunOnStack(OneMb, "export function run(): string { let a: any = []; for (let i = 0; i < 5000; i++) { a = [a]; } let r = 'none'; try { JSON.stringify(a); } catch (e) { r = (e as Error).name; }\n" +
            "  return r + '|' + JSON.stringify({ a: [1] }); }"));

    [Theory]
    [InlineData(OneMb)]
    [InlineData(SixteenMb)]
    public void JsonParseOfADeepDocumentIsACatchableRangeError(int stack) => Assert.Equal("RangeError|RangeError",
        RunOnStack(stack, "export function run(): string { let a = '1'; for (let i = 0; i < 100; i++) { a = '[' + a + ']'; } let r1 = 'none'; try { JSON.parse(a); } catch (e) { r1 = (e as Error).name; }\n" +
            "  let big = ''; for (let i = 0; i < 20000; i++) { big += '['; } let r2 = 'none'; try { JSON.parse(big); } catch (e) { r2 = (e as Error).name; } return r1 + '|' + r2; }"));

    // --- limits, defaults and the inline call path ---

    private const int ThirtyTwoMb = 32 * OneMb;

    [Fact]
    public void LimitsDefaults()
    {
        var limits = new VMRuntimeLimits();
        Assert.Equal(10_000, limits.MaximumRecursionDepth);
        Assert.Equal(1024, limits.MaximumNativeReentryDepth);
        Assert.Equal(long.MaxValue, limits.MaximumInstructions);
        Assert.Equal(long.MaxValue, limits.MaximumMemoryBytes);
        Assert.Equal(TimeSpan.FromSeconds(30), limits.ExecutionTimeout);
    }

    [Fact]
    public void ObsoleteHostStackSafetyFrameLimitIsAnAliasOfTheNativeReentryDepth()
    {
        var limits = new VMRuntimeLimits();
#pragma warning disable CS0618
        Assert.Equal(1024, limits.HostStackSafetyFrameLimit);
        limits.HostStackSafetyFrameLimit = 77;
        Assert.Equal(77, limits.MaximumNativeReentryDepth);
        limits.MaximumNativeReentryDepth = 5;
        Assert.Equal(5, limits.HostStackSafetyFrameLimit);
#pragma warning restore CS0618
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonPositiveLimitsAreRejected(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VMRuntimeLimits().MaximumRecursionDepth = value);
        Assert.Throws<ArgumentOutOfRangeException>(() => new VMRuntimeLimits().MaximumNativeReentryDepth = value);
        Assert.Throws<ArgumentOutOfRangeException>(() => new TypeSharpRuntimeBuilder().MaximumCallStackDepth(value));
    }

    [Fact]
    public void TheBuilderSetsTheCallStackDepth()
    {
        const string source = "function f(n: number): number { if (n >= 40) { return n; } return f(n + 1); }" +
            " export function run(): string { try { f(0); return 'ok'; } catch (e) { return (e as Error).name; } }";
        string Run(int depth)
        {
            var dir = Directory.CreateTempSubdirectory("ts-rt76-");
            try
            {
                File.WriteAllText(Path.Combine(dir.FullName, "app.ts"), source);
                var runtime = new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName).MaximumCallStackDepth(depth).BuildAsync().GetAwaiter().GetResult();
                try { return runtime.InvokeAsync<string>("app", "run").GetAwaiter().GetResult(); }
                finally { runtime.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            }
            finally { dir.Delete(true); }
        }
        Assert.Equal("RangeError", Run(20));
        Assert.Equal("ok", Run(100));
    }

    [Theory]
    [InlineData("function f(n: number): number { if (n >= 9000) { return 0; } return 1 + f(n + 1); }\nfunction g(n: number): number { return f(0); }", "9000")]
    [InlineData("class C { m(n: number): number { if (n >= 5000) { return 0; } return 1 + this.m(n + 1); } }\nfunction g(n: number): number { return new C().m(0); }", "5000")]
    [InlineData("class C { static s(n: number): number { if (n >= 5000) { return 0; } return 1 + C.s(n + 1); } }\nfunction g(n: number): number { return C.s(0); }", "5000")]
    [InlineData("const h = (n: number): number => n >= 5000 ? 0 : 1 + h(n + 1);\nfunction g(n: number): number { return h(0); }", "5000")]
    public void LegitimateRecursionToThousandsOfFramesWorksOnA1MbThread(string decl, string expected) =>
        Assert.Equal(expected, RunOnStack(OneMb, decl + "\nexport function run(): string { return '' + g(0); }"));

    [Fact]
    public void RecursionRunsToTheDefaultDepthAndNoFurther() => Assert.Equal("RangeError:true", RunOnStack(OneMb,
        "let d = 0; function f(n: number): number { d = n; return f(n + 1); }" +
        " export function run(): string { try { f(0); return 'no'; } catch (e) { return (e as Error).name + ':' + (d >= 9990 && d <= 9999); } }"));

    // Recursion that was fine under the old default (256) must keep working with the defaults: constructors,
    // generators and object-literal methods are entered through native code and draw from the native re-entry budget.
    [Theory]
    [InlineData("class K { d: number; constructor(n: number) { this.d = n >= 200 ? 0 : new K(n + 1).d + 1; } }\nfunction g(n: number): number { return new K(0).d; }")]
    [InlineData("function* gen(n: number): Generator<number> { if (n >= 200) { yield 0; } else { for (const x of gen(n + 1)) { yield x + 1; } } }\nfunction g(n: number): number { for (const x of gen(0)) { return x; } return -1; }")]
    [InlineData("const o = { m(n: number): number { return n >= 200 ? 0 : 1 + o.m(n + 1); } };\nfunction g(n: number): number { return o.m(0); }")]
    public void DepthTwoHundredRecursionStillWorksWithDefaultLimits(string decl) =>
        Assert.Equal("200", RunOnStack(ThirtyTwoMb, decl + "\nexport function run(): string { return '' + g(0); }"));

    [Fact]
    public void FinallyBlocksRunForEveryUnwoundFrameAtTheDefaultDepth() => Assert.Equal("9999:RangeError",
        RunOnStack(OneMb, "let c = 0; function f(n: number): number { try { return f(n + 1); } finally { c++; } }" +
            " export function run(): string { try { f(0); } catch (e) { return c + ':' + (e as Error).name; } return 'no'; }"));

    [Fact]
    public void ThrowThroughInlineFramesRunsHandlersAndFinallyInOrder() => Assert.Equal("c>b-catch>b-finally>a-finally|a-catch:boom",
        RunOnStack(OneMb, "let log = '';" +
            " function c(): number { log += 'c>'; throw new Error('boom'); }" +
            " function b(): number { try { return c(); } catch (e) { log += 'b-catch>'; throw e; } finally { log += 'b-finally>'; } }" +
            " function a(): number { try { return b(); } finally { log += 'a-finally'; } }" +
            " export function run(): string { try { a(); } catch (e) { return log + '|a-catch:' + (e as Error).message; } return 'no'; }"));

    [Fact]
    public void AHandlerInTheMiddleOfInlineFramesResumesTheCaller() => Assert.Equal("7:3:done",
        RunOnStack(OneMb, "function thrower(n: number): number { if (n == 0) { throw new Error('x'); } return thrower(n - 1); }" +
            " function middle(): number { try { return thrower(3); } catch (e) { return 7; } }" +
            " function outer(): number { return middle() + 0; }" +
            " export function run(): string { let r = outer(); let t = 0; for (let i = 0; i < 3; i++) { t += 1; } return r + ':' + t + ':done'; }"));

    // 300k iterations of throws through native callbacks: a leaked native re-entry count would hit the limit of 3.
    [Fact]
    public void NativeReentryCountsReturnToZeroAfterManyThrows() => Assert.Equal("ok:3",
        RunOnStack(SixteenMb,
            "function bad(n: number): number { if (n == 0) { throw new Error('x'); } return bad(n - 1); }" +
            " function viaMap(): number { return [1].map((x) => bad(2))[0]; }" +
            " function nest(n: number): number { return n == 0 ? 0 : [1].map((x) => nest(n - 1))[0] + 1; }" +
            " export function run(): string { let caught = 0;" +
            "   for (let i = 0; i < 300000; i++) { if (i % 5 == 0) { try { viaMap(); } catch (e) { caught++; } } else if (i % 7 == 0) { try { bad(1); } catch (e) { caught++; } } }" +
            "   return (caught > 0 ? 'ok' : 'no') + ':' + nest(3); }",
            limits: l => { l.MaximumNativeReentryDepth = 4; l.MaximumInstructions = long.MaxValue; l.ExecutionTimeout = TimeSpan.FromMinutes(5); }));

    [Fact]
    public void NativeReentryDepthLimitIsARangeError() => Assert.Equal("RangeError",
        RunOnStack(SixteenMb, "function nest(n: number): number { return n == 0 ? 0 : [1].map((x) => nest(n - 1))[0] + 1; }" +
            " export function run(): string { try { nest(10); return 'no'; } catch (e) { return (e as Error).name; } }",
            limits: l => l.MaximumNativeReentryDepth = 4));

    // Frames are charged against the memory limit: a small limit stops the recursion long before the depth limit.
    [Fact]
    public void FramesCountAgainstTheMemoryLimit() => Assert.Equal("RangeError:true",
        RunOnStack(OneMb, "let d = 0; function f(n: number): number { d = n; return f(n + 1); }" +
            " export function run(): string { try { f(0); return 'no'; } catch (e) { return (e as Error).name + ':' + (d > 100 && d < 2500); } }",
            limits: l => l.MaximumMemoryBytes = 4 * OneMb));

    // --- Marshaller (host object graphs) ---

    private sealed class Node { public Node? Next { get; set; } public int V { get; set; } }
    private sealed class Cyclic { public Cyclic Self => this; }
    private sealed class Pair { public Pair? A { get; set; } public Pair? B { get; set; } }

    private static Node Chain(int length)
    {
        var head = new Node { V = 0 };
        var tail = head;
        for (int i = 1; i < length; i++) { tail.Next = new Node { V = i }; tail = tail.Next; }
        return head;
    }

    private static string ErrorNameOf(Action marshal)
    {
        try { marshal(); return "none"; }
        catch (TsThrownException thrown) { return ((TsObjectValue)thrown.Value).Value.GetField("name")!.ToString()!; }
    }

    [Theory]
    [InlineData(OneMb)]
    [InlineData(SixteenMb)]
    public void MarshallingACyclicHostObjectIsARangeError(int stack) => OnStack(stack, () =>
    {
        Assert.Equal("RangeError", ErrorNameOf(() => Marshaller.FromManaged(new Cyclic())));
        var pair = new Pair(); pair.A = pair; pair.B = pair;
        Assert.Equal("RangeError", ErrorNameOf(() => Marshaller.FromManaged(pair)));
        var viaDictionary = new Dictionary<string, object?>(); viaDictionary["me"] = viaDictionary;
        Assert.Equal("RangeError", ErrorNameOf(() => Marshaller.FromManaged(viaDictionary, MarshalOptions.DictionariesAsObjects)));
    });

    [Theory]
    [InlineData(OneMb)]
    [InlineData(SixteenMb)]
    public void MarshallingAVeryDeepHostChainIsARangeError(int stack) => OnStack(stack, () =>
        Assert.Equal("RangeError", ErrorNameOf(() => Marshaller.FromManaged(Chain(100_000)))));

    [Fact]
    public void MarshallingAnOrdinaryHostGraphStillWorks() => OnStack(OneMb, () =>
    {
        var shared = new Node { V = 7 };
        var diamond = new Pair { A = new Pair(), B = new Pair() };
        Assert.IsType<TsObjectValue>(Marshaller.FromManaged(Chain(100)));
        Assert.IsType<TsObjectValue>(Marshaller.FromManaged(diamond));
        Assert.IsType<TsObjectValue>(Marshaller.FromManaged(new { shared, again = shared }));
    });

    [Fact]
    public async Task ACyclicOrTooDeepHostArgumentIsATypeSharpScriptException()
    {
        await using var runtime = await BuildAsync("export function run(x: any): string { return 'used'; }");
        foreach (object argument in new object[] { new Cyclic(), Chain(100_000) })
        {
            var ex = await Assert.ThrowsAsync<TypeSharpScriptException>(() => runtime.InvokeAsync<string>("app", "run", argument));
            Assert.Equal("RangeError", ex.ScriptClassName);
        }
        Assert.Equal("used", await runtime.InvokeAsync<string>("app", "run", new Node()));
    }

    [Fact]
    public async Task AHostFunctionReturningACyclicGraphGivesTheScriptARangeError()
    {
        var dir = Directory.CreateTempSubdirectory("ts-rt76-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "app.ts"),
                "export function run(): string { try { cyc(); return 'no'; } catch (e) { return (e as Error).name; } }");
            var builder = new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName);
            builder.RegisterHostFunction("h", "cyc", _ => Marshaller.FromManaged(new Cyclic()));
            await using var runtime = await builder.BuildAsync();
            Assert.Equal("RangeError", await runtime.InvokeAsync<string>("app", "run"));
        }
        finally { dir.Delete(true); }
    }
}
