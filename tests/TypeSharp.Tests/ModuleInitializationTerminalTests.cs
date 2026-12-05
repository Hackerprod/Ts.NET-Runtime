using TypeSharp.Hosting;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using VmEngine = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.Tests;

// RT-114: a module initialization that failed or was interrupted is never run again.
public sealed class ModuleInitializationTerminalTests
{
    // A script error at the top level: the first call, the later ones, and a reload with changed sources.
    [Fact]
    public async Task AScriptErrorAtModuleTopLevelFailsTheGenerationUntilChangedSourcesAreReloaded() => await With(async app =>
    {
        app.Write("tick(); const config: any = null; config.name; export function main(): number { return 1; }");
        var runtime = await app.BuildAsync(hotReload: true);
        Assert.True(runtime.IsReusable);
        Assert.Null(runtime.InitializationFailure);

        var first = await Assert.ThrowsAsync<TypeSharpScriptException>(() => runtime.InvokeAsync<int>("app", "main"));
        Assert.Equal("TypeError", first.ScriptClassName);
        Assert.False(runtime.IsReusable);
        Assert.Same(first, runtime.InitializationFailure);

        for (int i = 0; i < 2; i++)
        {
            var later = await Assert.ThrowsAsync<TypeSharpModuleInitializationException>(
                () => runtime.InvokeAsync<int>("app", "main"));
            Assert.Same(first, later.InnerException);
            Assert.Equal(runtime.ActiveGeneration!.Id, later.GenerationId);
            Assert.StartsWith("$module_init_", later.InitializerName);
            Assert.Contains(first.Message, later.Message);
        }
        Assert.Equal(1, app.Ticks);

        Assert.False(await runtime.ReloadAsync(app.Path)); // unchanged sources are not a new attempt
        Assert.False(runtime.IsReusable);

        app.Write("tick(); export function main(): number { return 2; }");
        Assert.True(await runtime.ReloadAsync(app.Path));
        Assert.True(runtime.IsReusable);
        Assert.Null(runtime.InitializationFailure);
        Assert.Equal(2, await runtime.InvokeAsync<int>("app", "main"));
        Assert.Equal(2, app.Ticks);
    });

    [Theory]
    [InlineData("memory", "const t: number[] = []; for (let i = 0; i < 100000; i++) t.push(i);")]
    [InlineData("instructions", "while (true) {}")]
    [InlineData("timeout", "while (true) {}")]
    [InlineData("cancel", "cancel();")]
    [InlineData("depth", "function again(): number { return again(); } again();")]
    [InlineData("script", "const x: any = null; x.y;")]
    [InlineData("host", "boom();")]
    [InlineData("host-own-cancellation", "abandon();")]
    [InlineData("timeout-in-a-comparator", "[2, 1].sort((a, b) => { while (true) {} });")]
    [InlineData("instructions-in-nested-comparators", "[2, 1].sort((a, b) => { [2, 1].sort((c, d) => { while (true) {} }); return 0; });")]
    [InlineData("timeout-in-nested-comparators", "[2, 1].sort((a, b) => { [2, 1].sort((c, d) => { while (true) {} }); return 0; });")]
    public async Task AnyFailureOfTheInitializationIsTerminal(string cause, string statement) => await With(async app =>
    {
        app.Write($"tick(); {statement} export function main(): number {{ return 1; }}");
        var runtime = await app.BuildAsync(limits: limits =>
        {
            limits.MaximumInstructions = cause.StartsWith("instructions") ? 100_000 : long.MaxValue;
            limits.MaximumMemoryBytes = cause == "memory" ? 200_000 : 64 << 20;
            if (cause.StartsWith("timeout")) limits.ExecutionTimeout = TimeSpan.FromMilliseconds(100);
        });
        using var cancellation = new CancellationTokenSource();
        app.Cancellation = cancellation;
        var token = cause == "cancel" ? cancellation.Token : CancellationToken.None;

        var first = await Assert.ThrowsAnyAsync<Exception>(() => runtime.InvokeAsync<int>("app", "main", token));
        Assert.IsNotType<TypeSharpModuleInitializationException>(first);
        if (cause == "cancel")
            Assert.Equal(token, Assert.IsAssignableFrom<OperationCanceledException>(first).CancellationToken);
        Assert.False(runtime.IsReusable);
        Assert.Same(first, runtime.InitializationFailure);
        var later = await Assert.ThrowsAsync<TypeSharpModuleInitializationException>(
            () => runtime.InvokeAsync<int>("app", "main"));
        Assert.Same(first, later.InnerException);
        Assert.DoesNotContain("limit", later.Message.Replace(first.Message, ""));
        Assert.Equal(1, app.Ticks);
        // The failure reaches the host as itself, however many natives it crossed.
        if (cause.StartsWith("instructions")) Assert.Equal("Execution limit exceeded", first.Message);
        if (cause.StartsWith("timeout")) Assert.IsAssignableFrom<OperationCanceledException>(first);
        if (cause == "host-own-cancellation") Assert.Equal("abandoned", first.Message);
    });

    // A host function re-enters during initialization, and the pending initializer of another module is refused
    // in the nested call. The refusal comes out of both calls as itself.
    [Fact]
    public async Task ARefusalInANestedCallDuringInitializationReachesTheHost() => await With(async app =>
    {
        app.Write("import { value } from './base'; tick(); while (true) {} export function main(): number { return value; }");
        app.Write("passThrough(); export const value = 1;", "base.ts");
        var runtime = await app.BuildAsync(limits: limits => limits.MaximumInstructions = 100_000);
        var first = await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.InvokeAsync<int>("app", "main"));
        Assert.Equal("Execution limit exceeded", first.Message);
        Assert.Same(first, runtime.InitializationFailure);
        var later = await Assert.ThrowsAsync<TypeSharpModuleInitializationException>(() => runtime.InvokeAsync<int>("app", "main"));
        Assert.Same(first, later.InnerException);
        Assert.Equal(1, app.Ticks);
    });

    [Fact]
    public async Task EveryWayOfCallingAFailedGenerationSaysSo() => await With(async app =>
    {
        app.Write("tick(); boom(); export function main(): number { return 1; }");
        var runtime = await app.BuildAsync();
        var handle = runtime.CreateFunctionHandle("main");
        var first = Assert.Throws<InvalidOperationException>(() => runtime.Invoke("main"));
        foreach (var call in new Action[]
                 {
                     () => runtime.Invoke("main"), () => runtime.InvokeWithLease("main"), () => handle.Invoke(),
                     () => runtime.CreateFunctionHandle("main"), () => runtime.Invoke("absent"),
                     () => runtime.InvokeAsync<int>("app", "main").GetAwaiter().GetResult(),
                 })
            Assert.Same(first, Assert.Throws<TypeSharpModuleInitializationException>(call).InnerException);
        Assert.Equal(1, app.Ticks);
    });

    [Fact]
    public async Task ACancellationBeforeTheFirstInitializerFailsNothing() => await With(async app =>
    {
        app.Write("tick(); export function main(): number { return 1; }");
        var runtime = await app.BuildAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => runtime.InvokeAsync<int>("app", "main", cancellation.Token));
        Assert.True(runtime.IsReusable);
        Assert.Equal(0, app.Ticks);
        Assert.Equal(1, await runtime.InvokeAsync<int>("app", "main"));
        Assert.Equal(1, app.Ticks);
    });

    [Fact]
    public async Task ACallWaitingForAnotherInitializationCanBeCancelledAndSharesItsOutcome() => await With(async app =>
    {
        app.Write("tick(); hold(); boom(); export function main(): number { return 1; }");
        var runtime = await app.BuildAsync();
        var initializing = Task.Run(() => runtime.Invoke("main"));
        Assert.True(app.Entered.Wait(TimeSpan.FromSeconds(20)));
        try
        {
            using var cancellation = new CancellationTokenSource(50);
            var cancelled = Assert.ThrowsAny<OperationCanceledException>(() => runtime.Invoke("main", null, cancellation.Token));
            Assert.Equal(cancellation.Token, cancelled.CancellationToken);
            Assert.True(runtime.IsReusable);
            var waiting = Task.Run(() => runtime.Invoke("main"));
            app.Release.Set();
            var first = await Assert.ThrowsAsync<InvalidOperationException>(() => initializing);
            Assert.Same(first, (await Assert.ThrowsAsync<TypeSharpModuleInitializationException>(() => waiting)).InnerException);
            Assert.Equal(1, app.Ticks);
        }
        finally { app.Release.Set(); }
    });

    [Fact]
    public async Task AFailureAHostFunctionSwallowsStillFailsTheInitialization() => await With(async app =>
    {
        app.Write("import { value } from './base'; tick(); boom(); export function main(): number { return value; }");
        app.Write("reenter(); export const value = 1;", "base.ts");
        var runtime = await app.BuildAsync();
        var first = await Assert.ThrowsAsync<TypeSharpModuleInitializationException>(() => runtime.InvokeAsync<int>("app", "main"));
        Assert.IsType<InvalidOperationException>(first.InnerException);
        Assert.Same(first.InnerException, runtime.InitializationFailure);
        Assert.Equal(1, app.Ticks);
    });

    [Fact]
    public async Task ARollbackReturnsToAGenerationThatDidNotFailAndNeverToOneThatDid() => await With(async app =>
    {
        var migrator = new CountingMigrator();
        app.Write("export function main(): number { return 1; }");
        var runtime = await app.BuildAsync(hotReload: true, migrator: migrator);
        Assert.Equal(1, await runtime.InvokeAsync<int>("app", "main"));
        app.Write("boom(); export function main(): number { return 2; }");
        Assert.True(await runtime.ReloadAsync(app.Path));
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.InvokeAsync<int>("app", "main"));
        Assert.False(runtime.IsReusable);

        app.Write("export function main(): number { return 3; }");
        Assert.True(await runtime.ReloadAsync(app.Path));
        Assert.Equal(1, migrator.Migrations); // nothing was migrated out of the failed generation
        Assert.Equal(3, await runtime.InvokeAsync<int>("app", "main"));
        Assert.True(await runtime.RollbackAsync());
        Assert.Equal(1, await runtime.InvokeAsync<int>("app", "main"));
        Assert.True(await runtime.RollbackAsync()); // back to the third, past the failed second
        Assert.Equal(3, await runtime.InvokeAsync<int>("app", "main"));
    });

    [Fact]
    public async Task ARollbackLeavesAFailedGeneration() => await With(async app =>
    {
        app.Write("export function main(): number { return 1; }");
        var runtime = await app.BuildAsync(hotReload: true);
        app.Write("boom(); export function main(): number { return 2; }");
        Assert.True(await runtime.ReloadAsync(app.Path));
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.InvokeAsync<int>("app", "main"));
        Assert.True(await runtime.RollbackAsync());
        Assert.True(runtime.IsReusable);
        Assert.Equal(1, await runtime.InvokeAsync<int>("app", "main"));
        Assert.False(await runtime.RollbackAsync());
    });

    [Fact]
    public async Task AContextOfTheEngineDoesNotRunOnAfterAFailedInitialization() => await With(async app =>
    {
        app.Write("const x: any = null; x.y; export function main(): number { return 1; }");
        var runtime = await app.BuildAsync();
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        var vm = new VmEngine();
        using var context = vm.CreateContext();
        var first = Assert.Throws<TypeSharpScriptException>(() => vm.Execute(image, "main", null, context));
        var later = Assert.Throws<TypeSharpModuleInitializationException>(() => vm.Execute(image, "main", null, context));
        Assert.Same(first, later.InnerException);
        Assert.Null(later.GenerationId);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var cancelled = vm.CreateContext(cancellation.Token);
        for (int i = 0; i < 2; i++)
            Assert.Throws<OperationCanceledException>(() => vm.Execute(image, "main", null, cancelled));
    });

    private sealed class CountingMigrator : TypeSharp.Hosting.HotReload.IGenerationMigrator
    {
        internal int Migrations;
        public bool CanMigrate(TypeSharp.Runtime.Generations.RuntimeGeneration from, TypeSharp.Runtime.Generations.RuntimeGeneration to) => true;
        public void Migrate(TypeSharp.Runtime.Generations.RuntimeGeneration from, TypeSharp.Runtime.Generations.RuntimeGeneration to) => Migrations++;
    }

    private sealed class App : IAsyncDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ts-rt114-init-");
        private TypeSharpRuntime? _runtime;
        internal int Ticks;
        internal CancellationTokenSource? Cancellation;
        internal readonly ManualResetEventSlim Entered = new();
        internal readonly ManualResetEventSlim Release = new();

        internal string Path => System.IO.Path.Combine(_directory.FullName, "app.ts");

        internal void Write(string source, string name = "app.ts") =>
            File.WriteAllText(System.IO.Path.Combine(_directory.FullName, name), source);

        internal async Task<TypeSharpRuntime> BuildAsync(bool hotReload = false, Action<VMRuntimeLimits>? limits = null,
            CountingMigrator? migrator = null)
        {
            var builder = new TypeSharpRuntimeBuilder().AddSourceDirectory(_directory.FullName)
                .RegisterHostFunction("h", "tick", _ => { Ticks++; return TsValue.Void; })
                .RegisterHostFunction("h", "boom", _ => throw new InvalidOperationException("boom"))
                .RegisterHostFunction("h", "abandon", _ => throw new OperationCanceledException("abandoned"))
                .RegisterHostFunction("h", "passThrough", _ => { _runtime!.Invoke("main"); return TsValue.Void; })
                .RegisterHostFunction("h", "cancel", _ => { Cancellation!.Cancel(); return TsValue.Void; })
                .RegisterHostFunction("h", "hold", _ =>
                {
                    Entered.Set();
                    Release.Wait(TimeSpan.FromSeconds(20));
                    return TsValue.Void;
                })
                .RegisterHostFunction("h", "reenter", _ =>
                {
                    try { _runtime!.Invoke("main"); }
                    catch (InvalidOperationException) { }
                    return TsValue.Void;
                });
            if (hotReload)
                builder.EnableHotReload().ConfigureHotReload(options =>
                {
                    options.DebounceInterval = TimeSpan.FromHours(1); // only the explicit reloads
                    if (migrator != null) options.Migrators.Add(migrator);
                });
            if (limits != null) builder.ConfigureLimits(limits);
            return _runtime = await builder.BuildAsync();
        }

        public async ValueTask DisposeAsync()
        {
            if (_runtime != null) await _runtime.DisposeAsync();
            _directory.Delete(recursive: true);
        }
    }

    private static async Task With(Func<App, Task> body)
    {
        await using var app = new App();
        await body(app);
    }
}
