using System.Buffers.Binary;
using TypeSharp.Hosting;
using TypeSharp.Interop.HostExports;
using TypeSharp.IR;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class NativePromiseResolveTests
{
    private const string Selector = "<native Promise resolve>";
    private const string LaneError = "Promise.resolve requires a primitive or live ordinary object literal without an own then property";
    private const string MissingPromise = "Undefined symbol: 'Promise'";
    private const string MissingResolve = "No member 'resolve' on type 'void'";

    [Fact]
    public async Task ScoutFormsPreserveResolvedTypeValueAndIdentity()
    {
        Assert.Equal(42d, await Run<double>("export async function main() { return (await Promise.resolve(41)) + 1; }\n"));
        Assert.Equal("p:ready", await Run<string>("export async function main() { return \"p:\" + (await Promise.resolve(\"ready\")); }\n"));
        Assert.True(await Run<bool>("export async function main() { return (await Promise.resolve(false)) === false; }\n"));
        Assert.True(await Run<bool>("export async function main() { return (await Promise.resolve()) === undefined; }\n"));
        Assert.True(await Run<bool>("export async function main() { const ready = {value:42}; return (await Promise.resolve(ready)) === ready; }\n"));
        Assert.True(await Run<bool>("export async function main() { return (await Promise.resolve(undefined)) === undefined; }\n"));
        Assert.True(await Run<bool>("""
            export async function main(): Promise<boolean> {
                let count = 0;
                const input = { value: 42 };
                const once = () => { count++; return input; };
                const resolved = await Promise.resolve(once());
                const a: number = await (Promise.resolve(1));
                const b: number = await ((Promise)).resolve(2);
                const c: number = await ((Promise.resolve))(3);
                const d: number = (await Promise.resolve(await Promise.resolve(4)));
                const n = await Promise.resolve(null);
                const u = await Promise.resolve(undefined);
                return resolved === input && count === 1 && (a + b + c + d) === 10 &&
                    n === null && u === undefined && n !== u &&
                    (await Promise.resolve(9007199254740993n)) === 9007199254740993n;
            }
            """));
    }

    [Fact]
    public async Task AsyncArrowOrdinaryAwaitAndHostTasksStayOnTheirOriginalPaths()
    {
        foreach (var source in new[]
        {
            "export const main = async (): Promise<number> => { return 42; };\n",
            "const inner = async (): Promise<number> => 41; export async function main(): Promise<number> { return (await inner()) + 1; };\n",
            "export async function main(): Promise<number> { return (await 41) + 1; }\n"
        })
            await AssertNumber(source, 42, 0);

        using var files = new Sources("export async function main(): Promise<number> { return await later(); }");
        var service = new ManagedTasks();
        await using var runtime = await files.Builder().AddHostService("service", service).BuildAsync();
        Assert.Equal(42d, await runtime.InvokeAsync<double>("app", "main"));
        service.Result = Task.FromException<int>(new InvalidOperationException("ordinary managed fault"));
        var fault = await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.InvokeAsync<double>("app", "main"));
        Assert.Equal("ordinary managed fault", fault.Message);
        service.Result = Task.FromCanceled<int>(new CancellationToken(canceled: true));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runtime.InvokeAsync<double>("app", "main"));
        Assert.Empty(Native(Linked(runtime)));
    }

    [Fact]
    public async Task LexicallySelectedPromiseIsNeverTheIntrinsic()
    {
        const string member = "export async function main() { return await Promise.resolve(1); }";
        const string moduleClass = "export class val { static resolve(n: number): number { return n + 45; } }";
        var ordinary = new (string Source, string? Peer, double Expected)[]
        {
            ("class Promise { static resolve(n: number): number { return n + 40; } } " + member, null, 41),
            ("const Promise = { resolve: (n: number) => n + 41 }; " + member, null, 42),
            ("export async function main() { const Promise = { resolve: (n: number) => n + 42 }; return await Promise.resolve(1); }", null, 43),
            ("export async function main() { function Promise() { return 44; } return await Promise(); }", null, 44),
            ("async function local(Promise: any) { return await Promise.resolve(1); } export async function main() { return await local({resolve: (x: number) => x + 44}); }", null, 45),
            ("import { val as Promise } from './peer'; " + member, moduleClass, 46),
            ("import Promise from './peer'; " + member, moduleClass.Replace("export class", "export default class"), 46)
        };
        foreach (var (source, peer, expected) in ordinary)
            await AssertNumber(source, expected, 0, peer);

        string[] rejected =
        [
            member + " const Promise = { resolve: (x: number) => x };",
            "export async function main() { const n = await Promise.resolve(1); const Promise = 9; return n; }",
            "export async function main() { const n = await Promise.resolve(1); const { deep: { Promise } } = { deep: { Promise: 1 } }; return n; }",
            "export async function main() { const n = await Promise.resolve(1); if (true) item: const Promise = 1; return n; }",
            "export async function main() { if (true) return await Promise.resolve(1); else const Promise = 1; return 9; }",
            "export async function main() { const n = await Promise.resolve(1); item: const x = 0, Promise = 1; return n; }",
            "export async function main() { for (let Promise = await Promise.resolve(1); false;) {} return 42; }",
            "export async function main() { while (false) const Promise = await Promise.resolve(1); return 42; }",
            "export async function main() { do const Promise = await Promise.resolve(1); while (false); return 42; }",
            "export async function main() { for (let n = await Promise.resolve(1); false;) const Promise = 1; return 42; }",
            "export async function main() { for (let n = 1; false;) const Promise = await Promise.resolve(1); return 42; }",
            "export async function main() { for (const Promise of [await Promise.resolve(1)]) {} return 42; }",
            "export async function main() { for (const Promise in { a: await Promise.resolve(1) }) {} return 42; }",
            "export async function main() { for (const a of [1]) const Promise = await Promise.resolve(1); return 42; }",
            "export async function main() { for (const a in { a: 1 }) const Promise = await Promise.resolve(1); return 42; }",
            "export async function main() { switch (1) { case await Promise.resolve(1): break; default: const Promise = 1; } return 42; }",
            "export async function main() { switch (1) { case 1: const n = await Promise.resolve(1); break; default: const Promise = 1; } return 42; }",
            "const f = function Promise(x: any = await Promise.resolve(1)) { return x; }; export function main() { return 42; }",
            "const f = function Promise() { return await Promise.resolve(1); }; export function main() { return 42; }",
            "const f = class Promise { static async go() { return await Promise.resolve(1); } }; export function main() { return 42; }"
        ];
        foreach (var source in rejected)
            await Reject(source, MissingPromise, MissingResolve);
        foreach (var clause in new[] { "* as Promise", "Promise, * as other", "other, * as Promise" })
        {
            // A namespace import named Promise is a module namespace (RT-05): `Promise.resolve`
            // resolves against the module exports, never to the intrinsic.
            bool namespaceNamedPromise = clause.EndsWith("* as Promise", StringComparison.Ordinal);
            await Reject("import " + clause + " from './peer'; " + member,
                namespaceNamedPromise ? "'resolve' is not exported from module" : MissingPromise,
                namespaceNamedPromise ? null : MissingResolve,
                "export default function one() { return 1; }");
        }

        foreach (var (source, peer, count) in new (string, string?, int)[]
        {
            ("interface Promise {} " + member, null, 1),
            ("type Promise = number; " + member, null, 1),
            ("import type { val as Promise } from './peer'; " + member, "export interface val {}", 1),
            ("import { val as Promise } from './peer'; " + member, "export interface val {}", 1),
            ("import type * as Promise from './peer'; " + member, "export interface val {}", 1),
            ("import type Promise, * as Promise from './peer'; " + member, "export default interface val {}", 1),
            ("import Promise, * as other from './peer'; " + member, "export default interface val {}", 1),
            ("export async function main() { if (false) { item: const Promise = 9; } return await Promise.resolve(1); }", null, 1),
            ("export async function main() { while (false) { const Promise = 9; } return await Promise.resolve(1); }", null, 1),
            ("export async function main() { do { const Promise = 9; } while (false); return await Promise.resolve(1); }", null, 1),
            ("export async function main() { let result: number = 0; for (let n = (result = await Promise.resolve(1)); false;) { const Promise = 9; } return result; }", null, 1),
            ("export async function main() { for (const a of [await Promise.resolve(1)]) const Promise = 9; return await Promise.resolve(1); }", null, 2),
            ("export async function main() { for (const a in { a: await Promise.resolve(1) }) const Promise = 9; return await Promise.resolve(1); }", null, 2),
            ("export async function main() { switch (await Promise.resolve(1)) { case 1: if (false) const Promise = 9; break; } return await Promise.resolve(1); }", null, 2),
            ("const f = function Promise() { return 9; }; const g = class Promise {}; " + member, null, 1),
            ("export async function main(n: number = await Promise.resolve(1)) { const Promise = 9; return n; }", null, 1),
        })
            await AssertNumber(source, 1, count, peer);

        // Both parameters are installed before defaults are bound.
        await AssertNumber("export async function main(x: number = await Promise.resolve(1), Promise: any = { resolve: (n: number) => n }) { return 1; }",
            1, 0, args: [3d, 4d]);
        await AssertNumber("export async function main() { { const Promise = { resolve: (n: number) => n }; const ignored = await Promise.resolve(9); } return await Promise.resolve(1); }", 1, 1);
        await Reject("const Promise = { resolve: (n: number) => n }; interface Promise {} " + member, "resolve");
        await Reject("import {val as Promise} from './peer'; interface Promise {} " + member, "resolve", peer: moduleClass);

        using var hostShadow = new Sources("interface Promise {} " + member);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            hostShadow.Builder().AddHostService("service", new ManagedTasks()).BuildAsync());
        Assert.Contains("resolve", exception.Message);
    }

    [Fact]
    public async Task OutOfLaneCallsAndValuesAreNotImplemented()
    {
        foreach (string expression in new[]
        {
            "await Promise.resolve<>(1)", "await Promise.resolve<number>(1)", "Promise.resolve(1)",
            "await Promise.resolve(Promise.resolve(1))", "await Promise?.resolve(1)", "await Promise.resolve?.(1)",
            "await Promise['resolve'](1)", "await Promise.resolve(...[1])", "await Promise.resolve(1, 2)",
            "await Promise.resolve`x`", "await (Promise.resolve(1) as any)", "await Promise.resolve(1)!",
            "await (false ? Promise.resolve(1) : 1)", "await (Promise.resolve(1) ?? 1)",
            "await (Promise.resolve(1) satisfies any)", "await void Promise.resolve(1)"
        })
            await Reject("export async function main() { return " + expression + "; }", MissingPromise);
        await Reject("export async function main() { const fn = Promise.resolve; return await fn(1); }", MissingPromise);

        const string source = """
            let hits = 0;
            function record(): number { hits++; return 1; }
            class Nominal {}
            async function completed() { return 1; }
            async function check(value: any) {
                try { await Promise.resolve(value); return "wrong"; }
                catch (e: any) { return e.name + "|" + e.message; }
            }
            export async function main() {
                const old: any = {};
                old["then"] = record;
                const during = await check(old);
                delete old["then"];
                return during === "TypeError|__LANE__" &&
                    (await check({then: 0})) === during &&
                    (await check({then: record})) === during &&
                    (await check([1])) === during &&
                    (await check(new Nominal())) === during &&
                    (await check(record)) === during &&
                    (await check(completed())) === during &&
                    (await Promise.resolve(old)) === old &&
                    hits === 0;
            }
            export async function outside() { return await Promise.resolve({then: record}); }
            """;
        using var files = new Sources(source.Replace("__LANE__", LaneError, StringComparison.Ordinal));
        await using var runtime = await files.Builder().BuildAsync();
        Assert.True(await runtime.InvokeAsync<bool>("app", "main"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.InvokeAsync<bool>("app", "outside"));
        Assert.Equal(LaneError, error.Message);
        using var nominal = new Sources("class Object {} export async function main() { return await Promise.resolve(new Object()); }");
        await using var nominalRuntime = await nominal.Builder().BuildAsync();
        Assert.Equal(LaneError, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            nominalRuntime.InvokeAsync<object>("app", "main"))).Message);
    }

    [Fact]
    public void StandaloneResolveUsesOnlyDirectCallAndExistingAwait()
    {
        var image = Compile("""
            export async function main(): Promise<boolean> {
                const p = { value: 42 };
                return (await Promise.resolve(p)) === p && (await Promise.resolve()) === undefined;
            }
            export function ordinary(): number { return 42; }
            """);
        byte[] bytes = Save(image);
        var fresh = Read(bytes);
        foreach (var module in new[] { image, fresh })
        {
            var main = Function(module, "main");
            var instructions = Instructions(main).ToArray();
            var calls = instructions.Where(i => i.Op == Opcodes.Call).ToArray();
            Assert.Equal(new[] { (Selector, 1), (Selector, 0) }, calls.Select(i => (i.Target, i.Arity)));
            Assert.All(calls, i => Assert.Equal(Opcodes.Await, main.Instructions[i.Offset + OpcodeFormats.InstructionSize(i.Op)]));
            Assert.DoesNotContain(instructions, i => i.Op is Opcodes.CallVirt or Opcodes.CallHost or Opcodes.LoadFunc);
            var vm = new Interpreter();
            Assert.True(Assert.IsType<TsBoolValue>(Unwrap(vm.Execute(module, "main"))).Value);
            Assert.Equal(42, Assert.IsType<TsInt32Value>(vm.Execute(module, "ordinary")).Value);
        }
        Assert.Equal(bytes, Save(fresh));
    }

    [Fact]
    public async Task LinkedResolveKeepsAuthorAndManagedTargetsSeparate()
    {
        const string left = """
            function duplicate(): number { return 17; }
            export function left(): number { return duplicate(); }
            class Promise { static resolve(n: number): number { return n + 30; } }
            export async function ordinary(): Promise<number> { return await Promise.resolve(3); }
            """;
        const string right = """
            function duplicate(): number { return 25; }
            export function right(): number { return duplicate(); }
            export async function main(): Promise<number> { return await Promise.resolve(right()); }
            """;
        foreach (var reverse in new[] { false, true })
        {
            using var files = new Sources(left, right);
            var ordered = reverse ? new[] { files.Peer, files.App } : new[] { files.App, files.Peer };
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(ordered[0]).AddSourceFile(ordered[1]).BuildAsync();
            var generation = runtime.ActiveGeneration!;
            var module = Linked(runtime);
            var duplicates = TypeSharpRuntime.FindDuplicateFunctionNames(generation.Modules.Values);
            Assert.Contains("duplicate", duplicates);
            foreach (var (name, entry) in new[] { ("app", "left"), ("peer", "right") })
            {
                var original = generation.Modules[name];
                Assert.Contains("duplicate", original.Bytecode.FunctionIndex.Keys);
                Assert.Contains(Instructions(Function(original.Bytecode, entry)), i => i.Op == Opcodes.Call && i.Target == "duplicate");
                var renamed = TypeSharpRuntime.BuildPrivateFunctionRenameMap(original, duplicates)["duplicate"];
                Assert.Equal("$module_" + name + "_duplicate", renamed);
                Assert.Contains(renamed, module.FunctionIndex.Keys);
                Assert.Contains(Instructions(Function(module, entry)), i => i.Op == Opcodes.Call && i.Target == renamed);
                Assert.Equal(Function(original.Bytecode, "duplicate").Instructions, Function(module, renamed).Instructions);
            }
            Assert.DoesNotContain("duplicate", module.FunctionIndex.Keys);
            Assert.Contains(Instructions(Function(module, "ordinary")), i => i.Op == Opcodes.Call && i.Target == "Promise::resolve");
            var before = Assert.Single(Native(generation.Modules["peer"].Bytecode));
            Assert.Equal(before, Assert.Single(Native(module)));
            Assert.Equal(17d, await runtime.InvokeAsync<double>("app", "left"));
            Assert.Equal(33d, await runtime.InvokeAsync<double>("app", "ordinary"));
            Assert.Equal(25d, await runtime.InvokeAsync<double>("peer", "main"));
            Assert.Equal(25d, await runtime.InvokeAsync<double>("peer", "main"));
            byte[] bytes = Save(module);
            var fresh = Read(bytes);
            Assert.Equal(bytes, Save(fresh));
            Assert.Equal(before, Assert.Single(Native(fresh)));
            var vm = new Interpreter();
            Assert.Equal(25, Assert.IsType<TsInt32Value>(Unwrap(vm.Execute(fresh, "main"))).Value);
            Assert.Equal(33d, Assert.IsType<TsFloat64Value>(Unwrap(vm.Execute(fresh, "ordinary"))).Value);
        }
    }

    [Fact]
    public async Task OrdinaryCompiledArtifactsRetainTheirOpcodesAndOutputs()
    {
        const string source = """
            class Promise { static resolve(n: number): number { return n + 1; } }
            const ordinary = async (): Promise<number> => 40;
            export async function main(): Promise<number> {
                return (await ordinary()) + (await Promise.resolve(1));
            }
            export function data(): string { return { "<native Promise resolve>": "<native Promise resolve>" }["<native Promise resolve>"]; }
            """;
        using var files = new Sources(source);
        await using var runtime = await files.Builder().BuildAsync();
        Assert.Equal(42d, await runtime.InvokeAsync<double>("app", "main"));
        Assert.Equal(Selector, await runtime.InvokeAsync<string>("app", "data"));
        foreach (var original in new[] { Compile(source), Linked(runtime) })
        {
            Assert.Empty(Native(original));
            var main = Instructions(Function(original, "main")).ToArray();
            Assert.Equal(2, main.Count(i => i.Op == Opcodes.Await));
            Assert.Equal(new[] { "ordinary", "Promise::resolve" }, main.Where(i => i.Op == Opcodes.Call).Select(i => i.Target));
            byte[] bytes = Save(original);
            var read = Read(bytes);
            Assert.Equal(bytes, Save(read));
            var vm = new Interpreter();
            Assert.Equal(42d, Assert.IsType<TsFloat64Value>(Unwrap(vm.Execute(read, "main"))).Value);
            Assert.Equal(Selector, Assert.IsType<TsStringValue>(vm.Execute(read, "data")).Value);
        }
    }

    public sealed class ManagedTasks
    {
        internal Task<int> Result = Task.FromResult(42);
        [TsExport("later")] public Task<int> Later() => Result;
        [TsExport("Promise")] public int HostValue() => 9;
    }

    private static async Task<T> Run<T>(string source)
    {
        using var files = new Sources(source);
        await using var runtime = await files.Builder().BuildAsync();
        return await runtime.InvokeAsync<T>("app", "main");
    }

    private static async Task AssertNumber(string source, double result, int native, string? peer = null, object[]? args = null)
    {
        using var files = new Sources(source, peer);
        await using var runtime = await files.Builder().BuildAsync();
        Assert.Equal(result, await runtime.InvokeAsync<double>("app", "main", args ?? []));
        Assert.Equal(native, Native(Linked(runtime)).Count());
    }

    private static async Task Reject(string source, string diagnostic, string? also = null, string? peer = null)
    {
        using var files = new Sources(source, peer);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var runtime = await files.Builder().BuildAsync();
        });
        Assert.Contains("Compilation failed", error.Message);
        Assert.Contains(diagnostic, error.Message);
        if (also != null) Assert.Contains(also, error.Message);
        Assert.Equal(peer == null ? 1 : 2, Directory.GetFiles(Path.GetDirectoryName(files.App)!).Length);
    }

    private sealed class Sources : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ts-gc16-");
        internal string App => Path.Combine(_directory.FullName, "app.ts");
        internal string Peer => Path.Combine(_directory.FullName, "peer.ts");
        internal Sources(string app, string? peer = null)
        {
            File.WriteAllText(App, app);
            if (peer != null) File.WriteAllText(Peer, peer);
        }
        internal TypeSharpRuntimeBuilder Builder() => new TypeSharpRuntimeBuilder().AddSourceDirectory(_directory.FullName);
        public void Dispose() => _directory.Delete(recursive: true);
    }

    private static BytecodeModule Compile(string source)
    {
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(source).Tokenize());
        var binder = new TypeSharp.Semantics.Binder.Binder();
        var bound = binder.Bind(parser.Parse("app.ts"));
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.GetErrors());
        return BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
    }

    private static BytecodeModule Linked(TypeSharpRuntime runtime) => runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!);

    private static BytecodeFunction Function(BytecodeModule module, string name) => module.Functions[module.FunctionIndex[name]];

    private static IEnumerable<(int Offset, byte Op, string? Target, int Arity)> Instructions(BytecodeFunction function)
    {
        var bytes = function.Instructions;
        for (int at = 0; at < bytes.Length; at += OpcodeFormats.InstructionSize(bytes[at]))
        {
            byte op = bytes[at];
            bool direct = op is Opcodes.Call or Opcodes.CallVirt or Opcodes.CallHost;
            string? target = direct ? function.StringConstants[BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at + 1))] : null;
            yield return (at, op, target, direct ? BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at + 5)) : -1);
        }
    }

    private static IEnumerable<(string Function, int Offset, byte Op, string? Target, int Arity)> Native(BytecodeModule module) =>
        module.Functions.SelectMany(f => Instructions(f).Where(i => i.Target == Selector)
            .Select(i => (f.Name, i.Offset, i.Op, i.Target, i.Arity)));

    private static TsValue? Unwrap(TsValue? value) => value is TsPromiseValue promise ? promise.Await() : value;

    private static byte[] Save(BytecodeModule image)
    {
        using var output = new MemoryStream();
        BytecodeSerializer.Serialize(output, image);
        return output.ToArray();
    }

    private static BytecodeModule Read(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        var image = BytecodeSerializer.Deserialize(input);
        Assert.Equal(input.Length, input.Position);
        return image;
    }
}
