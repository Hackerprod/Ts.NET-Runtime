using System.Reflection;
using TypeSharp.Hosting;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using VmEngine = TypeSharp.VM.Interpreter.Interpreter;
using VmContext = TypeSharp.VM.Interpreter.ExecutionContext;
using Builtins = TypeSharp.VM.Interpreter.Builtins;

namespace TypeSharp.Tests;

// RT-114: native loops that run no instruction answer to the cancellation, and an interrupted sort or
// generator is left in a state the next call can use. A script would be stopped at the instruction before a
// native without callbacks, so those are called directly under a context that is already cancelled.
public sealed class CooperativeCancellationTests
{
    [Theory]
    [InlineData("Array::join")]
    [InlineData("Array::slice")]
    [InlineData("Array::concat")]
    [InlineData("Array::flat")]
    [InlineData("Array::indexOf")]
    [InlineData("Array::includes")]
    [InlineData("Array::lastIndexOf")]
    [InlineData("Array::toReversed")]
    [InlineData("JSON::stringify")]
    public void ANativeWithoutCallbacksPolls(string name)
    {
        var array = new TsArray();
        for (int i = 0; i < 8; i++) array.Add(TsValue.FromInt32(i));
        Assert.True(Builtins.TryGet(name, out var builtin));
        TsValue[] args = name is "Array::indexOf" or "Array::includes" or "Array::lastIndexOf"
            ? [new TsArrayValue(array), TsValue.FromInt32(99)]
            : [new TsArrayValue(array)];
        builtin(args);
        Cancelled(() => builtin(args));
    }

    [Fact]
    public void ArrayConstructionAndRegexReplacementPoll()
    {
        Assert.True(Builtins.TryGet("Array::ctor", out var construct));
        Cancelled(() => construct([TsValue.FromInt32(8)]));
        Assert.True(Builtins.TryGet("String::replace", out var replace));
        Cancelled(() => replace([TsValue.FromString("aaaa"), new TsRegexValue("a", "g"), TsValue.FromString("b")]));
    }

    [Fact]
    public void TheDefaultSortPollsBeforeItWritesBack()
    {
        var array = new TsArray();
        for (int i = 8; i > 0; i--) array.Add(TsValue.FromString(i.ToString()));
        var sort = typeof(VmEngine).GetMethod("TrySortDefaultPrimitives", BindingFlags.Static | BindingFlags.NonPublic)!;
        Cancelled(() =>
        {
            try { sort.Invoke(null, [array]); }
            catch (TargetInvocationException ex) { throw ex.InnerException!; }
        });
        Assert.Equal("8", array.Get(0).ToString());
    }

    [Theory]
    [InlineData("PopulateMap")]
    [InlineData("PopulateSet")]
    public void FillingAMapOrASetPolls(string method)
    {
        var vm = new VmEngine();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var context = vm.CreateContext(cancellation.Token);
        var entry = new TsArray();
        entry.Add(TsValue.FromInt32(1));
        entry.Add(TsValue.FromInt32(2));
        var source = new TsArray();
        source.Add(new TsArrayValue(entry));
        object target = method == "PopulateMap" ? new TsMap() : new TsSet();
        var populate = typeof(VmEngine).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!;
        var thrown = Assert.Throws<TargetInvocationException>(() => populate.Invoke(vm,
            [target, new TsValue[] { new TsArrayValue(source) }, null, context, null]));
        Assert.IsAssignableFrom<OperationCanceledException>(thrown.InnerException);
    }

    // The array calls the host function itself: no instruction runs between two elements.
    [Fact]
    public async Task ANativeCallingTheHostStopsAfterTheCallThatCancels() => await With("""
        export function main(): number { [1, 2, 3, 4].forEach(cancel); return 0; }
        """, async (runtime, host) =>
    {
        var token = host.Arm();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runtime.InvokeAsync<double>("app", "main", token));
        Assert.Equal(1, host.Calls);
    });

    [Theory]
    [InlineData("a.sort((x, y) => { cancel(); return x - y; });")]
    [InlineData("const o = [[1], [2]]; o.sort((x, y) => { cancel(); return 0; });")]
    [InlineData("a.toSorted((x, y) => { cancel(); return x - y; });")]
    public async Task ACancelledSortThrowsTheCancellation(string sort) => await With($$"""
        export function main(): number { const a: number[] = [3, 2, 1]; {{sort}} return 0; }
        export function ping(): number { return 1; }
        """, async (runtime, host) =>
    {
        var token = host.Arm();
        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runtime.InvokeAsync<double>("app", "main", token));
        Assert.Equal(token, cancelled.CancellationToken);
        Assert.Equal(1, await runtime.InvokeAsync<double>("app", "ping"));
    });

    [Fact]
    public async Task ASortStoppedByTheInstructionLimitReportsTheLimit() => await With("""
        export function main(): number { const a: number[] = [3, 2, 1]; a.sort((x, y) => { while (true) {} }); return 0; }
        """, async (runtime, _) =>
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.InvokeAsync<double>("app", "main"));
        Assert.Equal("Execution limit exceeded", refused.Message);
    }, limits => limits.MaximumInstructions = 100_000);

    [Theory]
    [InlineData("function*", "g.next().value")]
    [InlineData("async function*", "(g.next() as any).value")]
    public async Task AnInterruptedGeneratorIsClosed(string kind, string next) => await With($$"""
        function slow(): number { cancel(); return 1; }
        {{kind}} gen() { while (true) { yield 10 + slow(); } }
        const g = gen();
        export function next(): any { return {{next}}; }
        """, async (runtime, host) =>
    {
        var token = host.Arm();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runtime.InvokeAsync<object>("app", "next", token));
        Assert.Null(await runtime.InvokeAsync<object>("app", "next"));
    });

    // The resume that finds the call stack full runs nothing, so the generator is still there afterwards.
    [Fact]
    public async Task ARefusedResumeLeavesAnAsyncGeneratorSuspended() => await With("""
        async function* gen() { yield 1; yield 2; }
        const g = gen();
        function deep(n: number): any { if (n > 0) return deep(n - 1); return g.next(); }
        export function tooDeep(): string { try { deep(7); } catch (e: any) { return e.name; } return "resumed"; }
        export function next(): any { return (g.next() as any).value; }
        """, async (runtime, _) =>
    {
        Assert.Equal("RangeError", await runtime.InvokeAsync<string>("app", "tooDeep"));
        Assert.Equal(1, Convert.ToInt32(await runtime.InvokeAsync<object>("app", "next")));
    }, limits => limits.MaximumRecursionDepth = 9);

    private static void Cancelled(Action native)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var context = new VmEngine().CreateContext(cancellation.Token);
        var previous = VmContext.Running;
        VmContext.Running = context;
        try { Assert.ThrowsAny<OperationCanceledException>(native); }
        finally { VmContext.Running = previous; }
    }

    private sealed class Host
    {
        private CancellationTokenSource? _source;
        internal int Calls;

        internal CancellationToken Arm() => (_source = new CancellationTokenSource()).Token;

        internal TsValue Cancel()
        {
            Calls++;
            _source?.Cancel();
            return TsValue.FromInt32(0);
        }
    }

    private static async Task With(string source, Func<TypeSharpRuntime, Host, Task> body,
        Action<VMRuntimeLimits>? limits = null)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt114-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"), source);
            var host = new Host();
            var builder = new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .RegisterHostFunction("h", "cancel", _ => host.Cancel());
            if (limits != null) builder.ConfigureLimits(limits);
            await using var runtime = await builder.BuildAsync();
            await body(runtime, host);
        }
        finally { directory.Delete(recursive: true); }
    }
}
