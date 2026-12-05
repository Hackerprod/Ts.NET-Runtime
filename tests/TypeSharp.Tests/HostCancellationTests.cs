using TypeSharp.Hosting;
using TypeSharp.Interop.Marshalling;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-114: the host cancels a call through its own token. The scripts cancel themselves through a host
// function, so nothing here depends on timing, except the call that waits for a task that never ends.
public sealed class HostCancellationTests
{
    private const string Source = """
        let caught = false;
        let finished = false;
        export function spin(): number {
            try { while (true) { cancel(); } }
            catch (e) { caught = true; }
            finally { finished = true; }
            return 0;
        }
        export function flags(): string { return caught + "," + finished; }
        export async function wait(): Promise<number> { await never(); return 1; }
        export function echo(a: number): number { return a; }
        """;

    [Theory]
    [InlineData("async")]
    [InlineData("invoke")]
    [InlineData("lease")]
    [InlineData("handle")]
    public async Task ACancelledCallThrowsTheHostTokenAndTheRuntimeStaysUsable(string entry) => await With(async (runtime, host) =>
    {
        await runtime.InvokeAsync<string>("app", "flags");
        var token = host.Arm();
        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Spin(runtime, entry, token));
        Assert.Equal(token, cancelled.CancellationToken);
        // Neither catch nor finally ran: a script cannot swallow a cancellation.
        Assert.Equal("false,false", await runtime.InvokeAsync<string>("app", "flags"));
    });

    [Theory]
    [InlineData("async")]
    [InlineData("invoke")]
    [InlineData("lease")]
    [InlineData("handle")]
    public async Task ACancelledTokenStopsTheCallBeforeAnythingRuns(string entry) => await With(async (runtime, host) =>
    {
        var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Spin(runtime, entry, cancellation.Token));
        Assert.Equal(cancellation.Token, cancelled.CancellationToken);
        Assert.Equal(0, host.Cancels);
        Assert.Equal("false,false", await runtime.InvokeAsync<string>("app", "flags"));
    });

    [Fact]
    public async Task TheTokenStillCancelsWithTheTimeoutDisabled() => await With(async (runtime, host) =>
    {
        var token = host.Arm();
        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runtime.InvokeAsync<double>("app", "spin", token));
        Assert.Equal(token, cancelled.CancellationToken);
    }, limits => limits.ExecutionTimeout = Timeout.InfiniteTimeSpan);

    [Fact]
    public async Task WaitingForAHostTaskIsCancelled() => await With(async (runtime, host) =>
    {
        var token = host.Arm();
        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runtime.InvokeAsync<double>("app", "wait", token));
        Assert.Equal(token, cancelled.CancellationToken);
    });

    [Fact]
    public async Task ATokenAmongTheScriptArgumentsIsRejected() => await With(async (runtime, _) =>
    {
        await Assert.ThrowsAsync<ArgumentException>(() => runtime.InvokeAsync<double>("app", "echo", 1, CancellationToken.None));
        Assert.Equal(1, await runtime.InvokeAsync<double>("app", "echo", CancellationToken.None, 1));
        Assert.Equal(2, await runtime.InvokeAsync<double>("app", "echo", 2));
    });

    [Fact]
    public void AContextOfTheEngineTakesAHostToken()
    {
        var vm = new Interpreter(new VMRuntimeLimits { ExecutionTimeout = TimeSpan.Zero });
        using var cancellation = new CancellationTokenSource();
        using (var expired = vm.CreateContext(cancellation.Token))
            Assert.True(expired.CancellationToken.IsCancellationRequested);
        var open = new Interpreter(new VMRuntimeLimits { ExecutionTimeout = Timeout.InfiniteTimeSpan });
        using var context = open.CreateContext(new Dictionary<string, TsValue>(), cancellation.Token);
        context.CheckCancellation();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(context.CheckCancellation);
    }

    [Fact]
    public void ACancellationInAHostPropertyIsNotReadAsNull() =>
        Assert.Throws<OperationCanceledException>(() => Marshaller.FromManaged(new Cancelled()));

    private sealed class Cancelled
    {
        public string Value => throw new OperationCanceledException();
    }

    private static async Task<object?> Spin(TypeSharpRuntime runtime, string entry, CancellationToken token) => entry switch
    {
        "async" => await runtime.InvokeAsync<double>("app", "spin", token),
        "invoke" => runtime.Invoke("spin", null, token),
        "lease" => runtime.InvokeWithLease("spin", null, token),
        _ => runtime.CreateFunctionHandle("spin").Invoke(token),
    };

    private sealed class Host
    {
        private CancellationTokenSource? _source;
        internal int Cancels;

        internal CancellationToken Arm() => (_source = new CancellationTokenSource()).Token;

        internal TsValue Cancel()
        {
            Cancels++;
            _source!.Cancel();
            return TsValue.Void;
        }

        internal TsValue Never()
        {
            _source!.CancelAfter(100);
            return Marshaller.FromManaged(new TaskCompletionSource<double>().Task);
        }
    }

    private static async Task With(Func<TypeSharpRuntime, Host, Task> body, Action<VMRuntimeLimits>? limits = null)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt114-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"), Source);
            var host = new Host();
            var builder = new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .RegisterHostFunction("h", "cancel", _ => host.Cancel())
                .RegisterHostFunction("h", "never", _ => host.Never());
            if (limits != null) builder.ConfigureLimits(limits);
            await using var runtime = await builder.BuildAsync();
            await body(runtime, host);
        }
        finally { directory.Delete(recursive: true); }
    }
}
