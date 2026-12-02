using TypeSharp.Hosting;
using TypeSharp.Interop.HostExports;
using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Parser = TypeSharp.Syntax.Parser.Parser;

namespace TypeSharp.Tests;

public sealed class RecoverableHostCallbackTests
{
    private const string Message = "Host function failed";

    [Fact]
    public async Task DirectRegistrationPreservesUnmarkedFailureAndOptsInAtTheOrigin()
    {
        const string source = """
            function nested() { return readProfile(); }
            export function read() {
                reportPhase("before");
                let result: any = null;
                try {
                    try { result = nested(); reportPhase("after"); }
                    catch (e: any) { reportPhase("inner"); result = e; }
                    finally { reportPhase("finally"); }
                } catch (e: any) { reportPhase("outer"); }
                return result;
            }
            export function unhandled() { return nested(); }
            export function originalThrow() {
                const original: any = {id: 17};
                try { try { throw original; } catch (e: any) { throw e; } }
                catch (e: any) { return e === original; }
                return false;
            }
            """;
        var original = new InvalidOperationException("private domain detail");
        var canceled = new OperationCanceledException("original cancellation");
        var phases = new List<string>();
        int mode = 0, hits = 0;
        await WithSource(source, async path =>
        {
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path)
                .RegisterHostFunction("profiles", "readProfile", _ =>
                {
                    hits++;
                    // This fixture models the same missing profile with an explicit opt-in.
                    return mode switch { 0 => throw original, 1 => throw Marker(),
                        2 => TsValue.FromInt32(42), 3 => null, _ => throw canceled };
                })
                .RegisterHostFunction("audit", "reportPhase", args =>
                {
                    phases.Add(Assert.IsType<TsStringValue>(Assert.Single(args)).Value);
                    return null;
                }).BuildAsync();

            Assert.Same(original, Assert.Throws<InvalidOperationException>(() => runtime.Invoke("read")));
            Assert.Equal(1, hits);
            Assert.Equal(new[] { "before" }, phases);

            mode = 1;
            phases.Clear();
            AssertSafeError(runtime.Invoke("read"));
            Assert.Equal(2, hits);
            Assert.Equal(new[] { "before", "inner", "finally" }, phases);
            var uncaught = Assert.Throws<TypeSharpScriptException>(() => runtime.Invoke("unhandled"));
            Assert.Equal(Message, uncaught.Message);
            Assert.IsType<TsThrownException>(uncaught.InnerException);
            Assert.Empty(uncaught.Data);
            Assert.Equal(3, hits);

            mode = 2;
            phases.Clear();
            Assert.Equal(42, Assert.IsType<TsInt32Value>(runtime.Invoke("read")).Value);
            Assert.Equal(new[] { "before", "after", "finally" }, phases);
            mode = 3;
            Assert.IsType<TsNull>(runtime.Invoke("read"));
            mode = 4;
            Assert.Same(canceled, Assert.Throws<OperationCanceledException>(() => runtime.Invoke("read")));
            Assert.Equal(6, hits);
            Assert.True(Assert.IsType<TsBoolValue>(runtime.Invoke("originalThrow")).Value);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PublicCallableAndStructuralRoutesKeepTheirDelegateAndArguments(bool isVirtual)
    {
        var image = Compile("""
            interface ExternalPort { readValue(seed: number): number; }
            export function virtualRoute(port: ExternalPort) {
                try { return port.readValue(17); } catch (e: any) { return e; }
            }
            export function callableRoute(fn: (seed: number) => number) {
                try { return fn(17); } catch (e: any) { return e; }
            }
            """);
        var vm = new Interpreter();
        TsValue receiver = new TsObjectValue(new TsObject("ExternalPortImpl"));
        string target = isVirtual ? "ExternalPortImpl::readValue" : "externalCallable";
        string entry = isVirtual ? "virtualRoute" : "callableRoute";
        TsValue argument = isVirtual ? receiver : new TsFunctionValue(target);
        int hits = 0, mode = 0;
        var original = new FormatException("private ordinary error");
        vm.RegisterHostFunction(target, (name, args) =>
        {
            hits++;
            Assert.Equal(target, name);
            Assert.Equal(isVirtual ? 2 : 1, args.Length);
            if (isVirtual) Assert.Same(receiver, args[0]);
            Assert.Equal(17, Assert.IsType<TsInt32Value>(args[^1]).Value);
            return mode switch { 0 => throw original, 1 => throw Marker(), 2 => TsValue.FromInt32(42), _ => null };
        });
        using var context = vm.CreateContext();
        Assert.Same(original, Assert.Throws<FormatException>(() => vm.Execute(image, entry, [argument], context)));
        mode = 1;
        AssertSafeError(vm.Execute(image, entry, [argument], context));
        mode = 2;
        Assert.Equal(42, Assert.IsType<TsInt32Value>(vm.Execute(image, entry, [argument], context)).Value);
        mode = 3;
        Assert.IsType<TsNull>(vm.Execute(image, entry, [argument], context));
        Assert.Equal(4, hits);
    }

    [Fact]
    public async Task SynchronousReflectedMarkerIsHandledButReturnedTaskFailureEscapes()
    {
        const string source = """
            export function read() {
                try { return profile(); } catch (e: any) { return e; }
            }
            export async function readFromAsyncCaller() {
                try { return profile(); } catch (e: any) { return e.message; }
            }
            export async function readLater() {
                try { return await later(); } catch (e: any) { return -1; }
            }
            """;
        var host = new Profiles();
        await WithSource(source, async path =>
        {
            await using var runtime = await new TypeSharpRuntimeBuilder()
                .AddSourceFile(path).AddHostService("profiles", host).BuildAsync();
            Assert.Same(host.Legacy, Assert.Throws<InvalidOperationException>(() => runtime.Invoke("read")));
            host.OptIn = true;
            AssertSafeError(runtime.Invoke("read"));
            Assert.Equal(Message, await runtime.InvokeAsync<string>("probe", "readFromAsyncCaller"));
            Assert.Equal(3, host.SyncHits);
            Assert.Equal(64, await runtime.InvokeAsync<int>("probe", "readLater"));
            host.FaultTask = true;
            var fault = await Assert.ThrowsAsync<InvalidOperationException>(
                () => runtime.InvokeAsync<int>("probe", "readLater"));
            Assert.Equal(host.Legacy.Message, fault.Message);
            Assert.Equal(2, host.AsyncHits);
        });
    }

    [Fact]
    public async Task LiveReentrantInstructionLimitIsNotACatchableHostFailure()
    {
        const string source = """
            export function outer() {
                try { reenter(); return 10; } catch (e: any) { return 11; }
            }
            export function inner() {
                let result = 0;
                try { for (let i = 0; i < 5000; i++) { result += i; } }
                catch (e: any) { return 12; }
                return result;
            }
            """;
        TypeSharpRuntime? ready = null;
        int hits = 0;
        await WithSource(source, async path =>
        {
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path)
                .ConfigureLimits(limits => limits.MaximumInstructions = 200)
                .RegisterHostFunction("controls", "reenter", _ => { hits++; return ready!.Invoke("inner"); })
                .BuildAsync();
            ready = runtime;
            Assert.StartsWith("Execution limit exceeded", Assert.Throws<InvalidOperationException>(() => runtime.Invoke("outer")).Message);
            Assert.Equal(1, hits);
        });
    }

    public sealed class Profiles
    {
        internal readonly InvalidOperationException Legacy = new("not the safe script message");
        internal bool OptIn, FaultTask;
        internal int SyncHits, AsyncHits;

        [TsExport("profile")]
        public int Profile()
        {
            SyncHits++;
            if (OptIn) throw Marker();
            throw Legacy;
        }

        [TsExport("later")]
        public Task<int> Later()
        {
            AsyncHits++;
            return FaultTask ? Task.FromException<int>(Legacy) : Task.FromResult(64);
        }
    }

    private static TsRecoverableHostException Marker()
    {
        var marker = new TsRecoverableHostException();
        marker.Data["private-host-key"] = "private-host-value";
        return marker;
    }

    private static void AssertSafeError(TsValue? value)
    {
        var error = Assert.IsType<TsObjectValue>(value).Value;
        Assert.Equal("Error", error.TypeName);
        Assert.Equal(new[] { "message", "name" }, error.Fields.Keys.OrderBy(key => key, StringComparer.Ordinal));
        Assert.Equal("Error", Assert.IsType<TsStringValue>(error.Fields["name"]).Value);
        Assert.Equal(Message, Assert.IsType<TsStringValue>(error.Fields["message"]).Value);
    }

    private static BytecodeModule Compile(string source)
    {
        var parser = new Parser(new Lexer(source).Tokenize());
        var binder = new Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var image = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(image);
        return image;
    }

    private static async Task WithSource(string source, Func<string, Task> test)
    {
        var scratch = Directory.CreateTempSubdirectory("ts-host-callback-");
        try
        {
            string path = Path.Combine(scratch.FullName, "probe.ts");
            File.WriteAllText(path, source);
            await test(path);
        }
        finally { scratch.Delete(recursive: true); }
    }
}
