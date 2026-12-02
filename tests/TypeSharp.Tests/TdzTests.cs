using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

/// <summary>
/// RT-58: a `let f = <arrow>` read before its initialiser is a catchable ReferenceError ("Cannot access 'f' before
/// initialization"), and a loop body no longer sees the previous iteration's closure.
/// </summary>
public sealed class TdzTests
{
    private const string Caught = "true:Cannot access 'f' before initialization";

    private static Task<string> Run(string source) => Rt08Harness.Run<string>(source);

    private static async Task<T> RunFiles<T>(Dictionary<string, string> files)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt58-");
        try
        {
            foreach (var (name, text) in files) File.WriteAllText(Path.Combine(directory.FullName, name), text);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName).BuildAsync();
            return await runtime.InvokeAsync<T>("app", "main");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static BytecodeModule Compile(string source)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt58c-");
        try
        {
            string path = Path.Combine(directory.FullName, "entry.ts");
            File.WriteAllText(path, source);
            var compilation = new TypeScriptCompilation(directory.FullName);
            compilation.AddSourceFile(path);
            var output = compilation.Compile();
            Assert.Empty(compilation.Diagnostics.GetErrors());
            return Assert.Single(output).Value.Bytecode;
        }
        finally { try { directory.Delete(true); } catch { } }
    }

    private static bool HasTdzCall(BytecodeModule module) =>
        module.Functions.Any(f => f.StringConstants.Any(s => s.StartsWith("Tdz::", StringComparison.Ordinal)));

    private static byte[] Image(BytecodeModule module)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, module);
        return stream.ToArray();
    }

    // ---- direct early use ------------------------------------------------------------------------------------

    [Fact]
    public async Task DirectEarlyCallIsACatchableReferenceError() =>
        Assert.Equal(Caught, await Run("export function main(): string { try { const r = f(); let f = () => 1; return \"no \" + r; } catch (e) { return (e instanceof ReferenceError) + \":\" + (e as Error).message; } }"));

    [Fact]
    public async Task ErrorNameIsReferenceError() =>
        Assert.Equal("ReferenceError", await Run("export function main(): string { try { const r = f(); let f = () => 1; return \"no\"; } catch (e) { return (e as Error).name; } }"));

    [Fact]
    public async Task UncaughtEarlyCallSurfacesAsAScriptReferenceError()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => Rt08Harness.Run<double>("export function main(): number { const r = f(); let f = () => 1; return r; }"));
        var script = Assert.IsType<TypeSharpScriptException>(error is TypeSharpScriptException ? error : error.InnerException ?? error);
        Assert.Equal("ReferenceError", script.ScriptClassName);
        Assert.Contains("Cannot access 'f' before initialization", script.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClosureCalledEarlyFails() =>
        Assert.Equal(Caught, await Run("export function main(): string { try { const g = () => f(); g(); let f = () => 1; return \"no\"; } catch (e) { return (e instanceof ReferenceError) + \":\" + (e as Error).message; } }"));

    [Fact]
    public async Task HoistedFunctionCalledBeforeTheLetFails() =>
        Assert.Equal(Caught, await Run("export function main(): string { try { const r = h(); let f = () => 1; function h(): number { return f(); } return \"no\" + r; } catch (e) { return (e instanceof ReferenceError) + \":\" + (e as Error).message; } }"));

    [Fact]
    public async Task HoistedFunctionInALoopFailsOnlyBeforeTheLet() =>
        Assert.Equal("EEE", await Run("export function main(): string { let r = \"\"; for (let i = 0; i < 3; i++) { try { r += h(); } catch (e) { r += \"E\"; } let f = () => i; function h(): number { return f(); } } return r; }"));

    [Fact]
    public async Task HoistedFunctionAfterTheLetStillWorks() =>
        Assert.Equal("5", await Run("export function main(): string { let f = () => 5; function h(): number { return f(); } return \"\" + h(); }"));

    [Fact]
    public async Task DefaultParameterOfAHoistedFunctionFails() =>
        Assert.Equal(Caught, await Run("export function main(): string { try { const r = h(); let f = () => 3; function h(x = f): number { return x(); } return \"no\" + r; } catch (e) { return (e instanceof ReferenceError) + \":\" + (e as Error).message; } }"));

    // ---- value reads and the shapes the call-failure branch cannot see ----------------------------------------

    [Theory]
    [InlineData("const g = f; return \"no\" + g;")]
    [InlineData("const r = f?.(); return \"no\" + r;")]
    [InlineData("const t = f === undefined; return \"no\" + t;")]
    [InlineData("const g = f ?? (() => 5); return \"no\" + g();")]
    [InlineData("const r = f!(); return \"no\" + r;")]
    [InlineData("const [a] = [f]; return \"no\" + a;")]
    [InlineData("const o = { f }; return \"no\" + typeof o.f;")]
    [InlineData("const s = JSON.stringify({ a: f }); return \"no\" + s;")]
    [InlineData("const r = (f)(); return \"no\" + r;")]
    public async Task EveryEarlyReadShapeThrowsReferenceError(string body) =>
        Assert.Equal(Caught, await Run("export function main(): string { try { " + body + " let f = () => 1; } catch (e) { return (e instanceof ReferenceError) + \":\" + (e as Error).message; } return \"end\"; }"));

    [Fact]
    public async Task SpreadCallBeforeTheLetThrowsReferenceError() =>
        Assert.Equal(Caught, await Run("export function main(): string { try { const a = [1, 2]; const r = f(...a); let f = (x: number, y: number) => x + y; return \"no\" + r; } catch (e) { return (e instanceof ReferenceError) + \":\" + (e as Error).message; } }"));

    [Fact]
    public async Task FinallyRunsThenTheReferenceErrorIsCaught() =>
        Assert.Equal("Ftrue", await Run("export function main(): string { let r = \"\"; try { try { r += f(); } finally { r += \"F\"; } } catch (e) { r += (e instanceof ReferenceError) + \"\"; } let f = () => 1; return r; }"));

    // ---- builtin callbacks --------------------------------------------------------------------------------------

    [Theory]
    [InlineData("arr.map(f)")]
    [InlineData("arr.forEach(f)")]
    [InlineData("arr.filter(f)")]
    [InlineData("arr.find(f)")]
    [InlineData("arr.findIndex(f)")]
    [InlineData("arr.findLast(f)")]
    [InlineData("arr.some(f)")]
    [InlineData("arr.every(f)")]
    [InlineData("arr.flatMap(f)")]
    [InlineData("arr.reduce(f, 0)")]
    [InlineData("arr.sort(f)")]
    [InlineData("arr.toSorted(f)")]
    [InlineData("Array.from([1, 2], f)")]
    public async Task BuiltinCallbackBeforeTheLetThrowsReferenceError(string call) =>
        Assert.Equal(Caught, await Run("export function main(): string { const arr: number[] = [3, 1, 2]; try { " + call + "; return \"silent\"; } catch (e) { return (e instanceof ReferenceError) + \":\" + (e as Error).message; } let f = (a: any, b: any) => 0; }"));

    [Fact]
    public async Task HoistedFunctionPassingTheLetAsACallbackFails() =>
        Assert.Equal("true", await Run("let seen = \"\"; function early() { return [1, 2].map(K); } try { early(); seen = \"silent\"; } catch (e) { seen = (e instanceof ReferenceError) + \"\"; } let K = (x: number) => x; export function main(): string { return seen; }"));

    [Fact]
    public async Task PinnedHostErrorsForOrdinaryNullCallbacksAreUnchanged()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => Rt08Harness.Run<double>("export function main(): number { const a: any = null; return [1].map(a).length; }"));
        Assert.DoesNotContain("before initialization", error.ToString(), StringComparison.Ordinal);
    }

    // ---- the loop wrong-answer bug --------------------------------------------------------------------------------

    [Fact]
    public async Task LoopSecondIterationDoesNotSeeThePreviousClosure() =>
        Assert.Equal("true:Cannot access 'f' before initialization;true:Cannot access 'f' before initialization;", await Run("export function main(): string { let r = \"\"; for (let i = 0; i < 3; i++) { if (i > 0) { try { r += f(); } catch (e) { r += (e instanceof ReferenceError) + \":\" + (e as Error).message + \";\"; } } let f = () => i; } return r; }"));

    [Fact]
    public async Task LoopPlainUncaughtCallFailsInsteadOfReturningTheStaleResult()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => Rt08Harness.Run<double>("export function main(): number { let s = 0; for (let i = 0; i < 2; i++) { if (i == 1) { s += f(); } let f = () => 7; } return s; }"));
        Assert.Contains("Cannot access 'f' before initialization", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoopCapturedBindingIsFreshEachIteration() =>
        Assert.Equal("200", await Run("export function main(): string { let c = 0; for (let i = 0; i < 3; i++) { if (i > 0) { try { c += g(); } catch (e) { c += (e instanceof ReferenceError) ? 100 : 1000; } } let g = () => i; } return \"\" + c; }"));

    [Fact]
    public async Task LoopStatementCallDoesNotRunThePreviousClosure() =>
        Assert.Equal("Rx0Rx1", await Run("export function main(): string { let log = \"\"; for (let i = 0; i < 2; i++) { try { f(i); log += \"silent\"; } catch (e) { log += (e instanceof ReferenceError) ? \"R\" : \"?\" + (e as Error).message; } let f = (n: number): void => { log += \"x\" + n; }; f(i); } return log; }"));

    [Fact]
    public async Task LoopWithTryFinallyKeepsTheFreshBindingPerIteration() =>
        Assert.Equal("F1FR1", await Run("export function main(): string { let log = \"\"; for (let i = 0; i < 2; i++) { try { try { if (i == 1) f(); } finally { log += \"F\"; } } catch (e) { log += \"R\"; } let f = () => 1; log += f(); } return log; }"));

    [Fact]
    public async Task LabeledContinueResetsTheBinding() =>
        Assert.Equal("11R11", await Run("export function main(): string { let log = \"\"; outer: for (let i = 0; i < 3; i++) { for (let j = 0; j < 2; j++) { try { if (i == 1) f(); } catch (e) { log += \"R\"; continue outer; } let f = () => 1; log += f(); } } return log; }"));

    [Fact]
    public async Task GeneratorLoopResetsTheBindingPerIteration() =>
        Assert.Equal("100,-1,110,-1,120", await Run("function* g(): Generator<number> { for (let i = 0; i < 3; i++) { try { if (i > 0) f(); } catch (e) { yield -1; } let f = () => i * 10; yield 100 + f(); } } export function main(): string { return Array.from(g()).join(\",\"); }"));

    [Fact]
    public async Task GeneratorCapturedLoopResetsTheBindingPerIteration() =>
        Assert.Equal("303", await Run("function* gen(): Generator<number, void, undefined> { for (let i = 0; i < 3; i++) { try { yield f(); } catch (e) { yield 100 + i; } let f = () => i; } } export function main(): string { const g = gen(); const a = g.next().value as number; const b = g.next().value as number; const c = g.next().value as number; return \"\" + (a + b + c); }"));

    [Fact]
    public async Task GeneratorEarlyCallIsAReferenceError() =>
        Assert.Equal("-9", await Run("function* gen(): Generator<number, void, undefined> { try { const r = f(); yield r; } catch (e) { yield (e instanceof ReferenceError) ? -1 : -2; } let f = () => 1; yield f(); } export function main(): string { const g = gen(); const a = g.next().value as number; const b = g.next().value as number; return \"\" + (a * 10 + b); }"));

    [Fact]
    public async Task AsyncEarlyCallIsAReferenceError() =>
        Assert.Equal("-1", await Run("export async function main(): Promise<string> { let s = 0; try { await Promise.resolve(1); s = f(); } catch (e) { s = (e instanceof ReferenceError) ? -1 : -2; } let f = () => 1; return \"\" + s; }"));

    [Fact]
    public async Task AsyncLoopResetsTheBindingAcrossAwait() =>
        Assert.Equal("0R1R2", await Run("export async function main(): Promise<string> { let log = \"\"; for (let i = 0; i < 3; i++) { try { if (i > 0) { await Promise.resolve(1); f(); } } catch (e) { log += \"R\"; } let f = () => i; log += f(); } return log; }"));

    [Fact]
    public async Task PerIterationBoxesStillHoldClosuresCreatedBeforeTheLet() =>
        Assert.Equal("RRR012", await Run("export function main(): string { const fs: Array<() => number> = []; let log = \"\"; for (let i = 0; i < 3; i++) { fs.push(() => f()); try { f(); } catch (e) { log += \"R\"; } let f = () => i; } for (const q of fs) log += q(); return log; }"));

    // ---- module level -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task ModuleLevelEarlyCallThroughAFunctionDeclaration() =>
        Assert.Equal("true:Cannot access 'K' before initialization/11", await Run("let seen = \"\"; function early(): number { return K(); } try { seen = \"v\" + early(); } catch (e) { seen = (e instanceof ReferenceError) + \":\" + (e as Error).message; } let K = () => 11; export function main(): string { return seen + \"/\" + K(); }"));

    [Fact]
    public async Task ModuleLevelBuiltinCallbackBeforeTheLetThrowsReferenceError() =>
        Assert.Equal("1", await Run("const arr = [1, 2, 3]; let seen = 0; try { arr.forEach(K); } catch (e) { seen = (e instanceof ReferenceError) ? 1 : 2; } let K = (x: number) => { seen += 10; }; export function main(): string { return \"\" + seen; }"));

    [Fact]
    public async Task ModuleLevelClassMethodReadingTheLetEarlyFails() =>
        Assert.Equal("R3", await Run("let log = \"\"; try { log += new A().m(); } catch (e) { log += (e instanceof ReferenceError) ? \"R\" : \"?\"; } let f = () => 3; class A { m(): number { return f(); } } export function main(): string { return log + new A().m(); }"));

    [Fact]
    public async Task ModuleInitialiserCallingEarlyIsUncaughtReferenceError()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => Rt08Harness.Run<double>("const r = early(); let K = () => 12; function early(): number { return K(); } export function main(): number { return r; }"));
        Assert.Contains("Cannot access 'K' before initialization", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MultiModuleExportedLetArrowAndEarlyGuardedFunction() =>
        Assert.Equal(210d, await RunFiles<double>(new()
        {
            ["app.ts"] = "import { K, viaZ } from './lib';\nexport function main(): number { return K(1) * 100 + viaZ(); }\n",
            ["lib.ts"] = "export let K = (n: number): number => n + 1;\nexport function callEarly(): number { try { return Z(); } catch (e) { return -1; } }\nlet Z = () => 5;\nexport function viaZ(): number { return callEarly() + Z(); }\n",
        }));

    // ---- correct programs: same answers, flagged-but-correct shapes included -----------------------------------------

    [Theory]
    [InlineData("export function main(): string { let fact = (n: number): number => n <= 1 ? 1 : n * fact(n - 1); let a = () => b(); let b = () => 3; return \"\" + (fact(5) + a()); }", "123")]
    [InlineData("export function main(): string { let a = (n: number): number => n == 0 ? 0 : b(n - 1); let b = (n: number): number => n == 0 ? 1 : a(n - 1); return \"\" + (a(7) * 10 + b(7)); }", "10")]
    [InlineData("let a = (n: number): number => n == 0 ? 0 : b(n - 1); let b = (n: number): number => n == 0 ? 1 : a(n - 1); export function main(): string { return \"\" + (a(7) * 10 + b(7)); }", "10")]
    [InlineData("export function main(): string { let f = () => 1; f = () => 2; return \"\" + f(); }", "2")]
    [InlineData("export function main(): string { switch (1) { case 0: { let q = () => 3; break; } case 1: { return \"4\"; } } return \"0\"; }", "4")]
    // flagged but correct: callbacks registered before the declaration and called after it
    [InlineData("export function main(): string { const hs: Array<() => number> = []; hs.push(() => cb()); let cb = () => 4; return \"\" + hs[0](); }", "4")]
    [InlineData("let handlers: Array<() => number> = []; function on(h: () => number): void { handlers.push(h); } on(() => later()); let later = () => 9; export function main(): string { return \"\" + handlers[0](); }", "9")]
    [InlineData("let cb: (() => number) | null = null; function setup(): void { cb = () => impl(); } setup(); let impl = () => 5; export function main(): string { return \"\" + cb!(); }", "5")]
    // flagged but correct: a hoisted function reading a later let arrow as a value, called after the let
    [InlineData("export function main(): string { const hs: Array<() => number> = []; function reg(): void { hs.push(cb); } let cb = () => 4; reg(); return \"\" + hs[0](); }", "4")]
    [InlineData("export function main(): string { let f = () => 5; function h(): number { return f(); } return \"\" + h(); }", "5")]
    // flagged but correct: export list before the declaration; module class method used after the let
    [InlineData("export { K }; export function main(): string { return \"\" + K(); } let K = () => 12;", "12")]
    [InlineData("let f = () => 3; class A { m(): number { return f(); } } export function main(): string { return \"\" + new A().m(); }", "3")]
    public async Task CorrectProgramsKeepTheirResults(string source, string expected) =>
        Assert.Equal(expected, await Run(source));

    // ---- documented gaps: these do not throw (silent on the base too) ------------------------------------------------

    [Fact]
    public async Task TypeofBeforeInitStillReportsFunction() =>
        Assert.Equal("function", await Run("export function main(): string { const t = typeof f; let f = () => 1; return t; }"));

    [Fact]
    public async Task AssignmentBeforeInitDoesNotThrow() =>
        Assert.Equal("assigned,1", await Run("export function main(): string { let log = \"\"; try { f = () => 5; log += \"assigned,\"; } catch (e) { log += \"threw,\"; } let f = () => 1; log += f(); return log; }"));

    [Fact]
    public async Task NewOfAnUninitialisedLetArrowDoesNotThrowTheReferenceError()
    {
        // The callee of `new` is not a call-failure branch (same silent behaviour as before RT-58).
        var result = await Record.ExceptionAsync(() => Run("export function main(): string { const r = new f(); let f = () => 1; return \"done\"; }"));
        if (result != null) Assert.DoesNotContain("before initialization", result.ToString(), StringComparison.Ordinal);
    }

    // ---- bytecode shape ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("export function main(): number { let fact = (n: number): number => n <= 1 ? 1 : n * fact(n - 1); let a = () => b(); let b = () => 3; return fact(5) + a(); }")]
    [InlineData("export function main(): number { let a = (n: number): number => n == 0 ? 0 : b(n - 1); let b = (n: number): number => n == 0 ? 1 : a(n - 1); return a(7) * 10 + b(7); }")]
    [InlineData("let a = (n: number): number => n == 0 ? 0 : b(n - 1); let b = (n: number): number => n == 0 ? 1 : a(n - 1); export function main(): number { return a(7) * 10 + b(7); }")]
    [InlineData("export function main(): number { let f = () => 1; f = () => 2; return f(); }")]
    [InlineData("export function main(): number { switch (1) { case 0: { let q = () => 3; break; } case 1: { return 4; } } return 0; }")]
    [InlineData("export function main(): number { let f = () => 5; function h(): number { return f(); } return h(); }")]
    [InlineData("export function main(): number { let s = 0; for (let i = 0; i < 3; i++) { let f = (n: number): number => n + i; s += f(1); } return s; }")]
    public void ProgramsWithoutAnEarlyReferenceEmitNoTdzCall(string source)
    {
        var module = Compile(source);
        Assert.False(HasTdzCall(module));
        // Without a Tdz call the image keeps its incumbent version.
        Assert.NotEqual(22, BitConverter.ToInt32(Image(module), 4));
    }

    [Theory]
    [InlineData("export function main(): number { let s = 0; for (let i = 0; i < 2; i++) { if (i == 1) { s += f(); } let f = () => 7; } return s; }")]
    [InlineData("export function main(): number { const hs: Array<() => number> = []; hs.push(() => cb()); let cb = () => 4; return hs[0](); }")]
    [InlineData("let handlers: Array<() => number> = []; function on(h: () => number): void { handlers.push(h); } on(() => later()); let later = () => 9; export function main(): number { return handlers[0](); }")]
    [InlineData("export function main(): number { const hs: Array<() => number> = []; function reg(): void { hs.push(cb); } let cb = () => 4; reg(); return hs[0](); }")]
    [InlineData("export { K }; export function main(): number { return K(); } let K = () => 12;")]
    public void PossiblyEarlyShapesEmitTheSentinelAndWriteVersion22(string source)
    {
        var module = Compile(source);
        Assert.True(HasTdzCall(module));
        Assert.Equal(22, BitConverter.ToInt32(Image(module), 4));
    }

    [Fact]
    public void ImageRoundTripAtVersion22RunsTheEarlyCallAndTheCallbackProbe()
    {
        foreach (var source in new[]
        {
            "export function main(): string { let r = \"\"; for (let i = 0; i < 3; i++) { if (i > 0) { try { r += f(); } catch (e) { r += (e instanceof ReferenceError) + \";\"; } } let f = () => i; } return r; }",
            "export function main(): string { const arr: number[] = [3, 1, 2]; try { arr.map(f); return \"silent\"; } catch (e) { return (e instanceof ReferenceError) + \":\" + (e as Error).message; } let f = (x: number) => x; }",
        })
        {
            var module = Compile(source);
            var bytes = Image(module);
            Assert.Equal(22, BitConverter.ToInt32(bytes, 4));
            var loaded = BytecodeSerializer.Deserialize(new MemoryStream(bytes));
            Assert.Equal(bytes, Image(loaded));
            var expected = Assert.IsType<TsStringValue>(new Interpreter().Execute(module, "main")).Value;
            Assert.Equal(expected, Assert.IsType<TsStringValue>(new Interpreter().Execute(loaded, "main")).Value);
            Assert.Contains("true", expected, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FlaggedButCorrectProgramsGrowOnlyByTheInit()
    {
        // Documented cost: +35..+67 bytes for programs that are flagged but never take the early path.
        var flagged = Compile("export function main(): number { const hs: Array<() => number> = []; hs.push(() => cb()); let cb = () => 4; return hs[0](); }");
        var plain = Compile("export function main(): number { const hs: Array<() => number> = []; let cb = () => 4; hs.push(() => cb()); return hs[0](); }");
        Assert.True(HasTdzCall(flagged));
        Assert.False(HasTdzCall(plain));
        long Size(BytecodeModule m) => Image(m).Length;
        Assert.InRange(Size(flagged) - Size(plain), 20, 120);
    }
}
