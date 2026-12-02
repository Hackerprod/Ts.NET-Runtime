using Xunit;

namespace TypeSharp.Tests;

/// <summary>RT-49: a `let` initialised with an arrow is a variable holding a closure, so reassignment takes effect.</summary>
public sealed class ReassignedFunctionVariableTests
{
    private const string J = "function J(a: any[]): string { return a.join(\",\"); }\n";

    private static Task<string> Run(string body) => Rt08Harness.Run<string>(J + body);

    [Fact]
    public async Task ReassignedLetArrowCallsTheNewArrow() =>
        Assert.Equal("5", await Run("export function main(): string { let f = () => -1; f = () => 5; return J([f()]); }"));

    [Fact]
    public async Task ReassignedWithTypeAnnotation() =>
        Assert.Equal("5", await Run("export function main(): string { let f: () => number = () => -1; f = () => 5; return J([f()]); }"));

    [Fact]
    public async Task ReassignedWithParameters() =>
        Assert.Equal("1,5", await Run("export function main(): string { let f = (a: number) => a; const before = f(1); f = (a: number) => 5; return J([before, f(1)]); }"));

    [Fact]
    public async Task ReassignedInsideIf() =>
        Assert.Equal("5,-1", await Run("function pick(flag: boolean): number { let f = () => -1; if (flag) { f = () => 5; } return f(); } export function main(): string { return J([pick(true), pick(false)]); }"));

    [Fact]
    public async Task ReassignedInsideLoop() =>
        Assert.Equal("2", await Run("export function main(): string { let f = () => 0; for (let i = 1; i <= 2; i++) { f = () => i; } return J([f()]); }"));

    [Fact]
    public async Task ReassignmentIsSeenByClosures() =>
        Assert.Equal("-1,5", await Run("export function main(): string { let f = () => -1; const g = () => f(); const first = g(); f = () => 5; return J([first, g()]); }"));

    [Fact]
    public async Task ReassignedVariablePassedAsCallback() =>
        Assert.Equal("6,10", await Run("export function main(): string { let f = (x: number) => x * 2; const a = [1, 2, 3].map(f); f = (x: number) => x * 10; const b = [1].map(f); return J([a[2], b[0]]); }"));

    [Fact]
    public async Task ReassignedParameter() =>
        Assert.Equal("5", await Run("function run(f: () => number): number { f = () => 5; return f(); } export function main(): string { return J([run(() => -1)]); }"));

    [Fact]
    public async Task ReassignedProperty() =>
        Assert.Equal("5", await Run("export function main(): string { const o = { f: () => -1 }; o.f = () => 5; return J([o.f()]); }"));

    [Fact]
    public async Task ModuleLevelLetIsReassignable() =>
        Assert.Equal("-1,5", await Run("let handler = () => -1; export function main(): string { const first = handler(); handler = () => 5; return J([first, handler()]); }"));

    [Fact]
    public async Task UnreassignedLetStillWorks() =>
        Assert.Equal("3,6", await Run("export function main(): string { let f = (a: number) => a * 3; let g = () => 6; return J([f(1), g()]); }"));

    [Fact]
    public async Task LetArrowCapturesAndMutatesState() =>
        Assert.Equal("1,2", await Run("export function main(): string { let n = 0; let inc = () => { n++; return n; }; return J([inc(), inc()]); }"));

    [Fact]
    public async Task ConstArrowStillCallsDirectly() =>
        Assert.Equal("1,2,8", await Run("export function main(): string { const a = () => 1; const b = (x: number) => x + 1; const fact = (n: number): number => n <= 1 ? 1 : n * 2; return J([a(), b(1), fact(4)]); }"));

    [Fact]
    public async Task ConstArrowCanRecurse() =>
        Assert.Equal("120", await Run("export function main(): string { const fact = (n: number): number => n <= 1 ? 1 : n * fact(n - 1); return J([fact(5)]); }"));

    // Recursion: the variable is in scope inside its own initializer.

    [Fact]
    public async Task SelfRecursiveLetArrow() =>
        Assert.Equal("120", await Run("export function main(): string { let fact = (n: number): number => n <= 1 ? 1 : n * fact(n - 1); return J([fact(5)]); }"));

    [Fact]
    public async Task SelfRecursiveModuleLevelLetArrow() =>
        Assert.Equal("120", await Run("let fact = (n: number): number => n <= 1 ? 1 : n * fact(n - 1); export function main(): string { return J([fact(5)]); }"));

    [Fact]
    public async Task SelfRecursiveLetArrowWithoutReturnAnnotation() =>
        Assert.Equal("8", await Run("export function main(): string { let fib = (n: number) => n < 2 ? n : fib(n - 1) + fib(n - 2); return J([fib(6)]); }"));

    [Fact]
    public async Task MutuallyRecursiveLocalLetArrows() =>
        Assert.Equal("true,false", await Run("export function main(): string { let isEven = (n: number): boolean => n == 0 ? true : isOdd(n - 1); let isOdd = (n: number): boolean => n == 0 ? false : isEven(n - 1); return J([isEven(4), isEven(3)]); }"));

    [Fact]
    public async Task MutuallyRecursiveModuleLevelLetArrows() =>
        Assert.Equal("true,false", await Run("let isEven = (n: number): boolean => n == 0 ? true : isOdd(n - 1); let isOdd = (n: number): boolean => n == 0 ? false : isEven(n - 1); export function main(): string { return J([isEven(4), isEven(3)]); }"));

    [Fact]
    public async Task LetArrowCallsLaterDeclaredLetArrow() =>
        Assert.Equal("11", await Run("export function main(): string { let first = (): number => second() + 1; let second = (): number => 10; return J([first()]); }"));

    [Fact]
    public async Task ModuleLevelLetArrowCallsLaterDeclaredLetArrow() =>
        Assert.Equal("11", await Run("let first = (): number => second() + 1; let second = (): number => 10; export function main(): string { return J([first()]); }"));

    [Fact]
    public async Task RecursionThroughPropertyHoldingTheFunction() =>
        Assert.Equal("120", await Run("export function main(): string { const o = { f: (n: number): number => n }; let g = (n: number): number => n <= 1 ? 1 : n * o.f(n - 1); o.f = g; return J([g(5)]); }"));

    [Fact]
    public async Task RecursionThroughArrayHoldingTheFunction() =>
        Assert.Equal("120", await Run("export function main(): string { const table: ((n: number) => number)[] = []; let g = (n: number): number => n <= 1 ? 1 : n * table[0](n - 1); table.push(g); return J([g(5)]); }"));

    [Fact]
    public async Task AsyncSelfRecursiveLetArrow() =>
        Assert.Equal("120", await Run("export async function main(): Promise<string> { let fact = async (n: number): Promise<number> => n <= 1 ? 1 : n * await fact(n - 1); return J([await fact(5)]); }"));

    [Fact]
    public async Task SelfRecursiveLetArrowInsideGenerator() =>
        Assert.Equal("6,24", await Run("function* g(): Generator<number> { let f = (n: number): number => n <= 1 ? 1 : n * f(n - 1); yield f(3); yield f(4); } export function main(): string { const it = g(); const a = it.next().value as number; const b = it.next().value as number; return J([a, b]); }"));

    [Fact]
    public async Task MutuallyRecursiveLetArrowsInsideAsyncFunction() =>
        Assert.Equal("true", await Run("async function run(): Promise<string> { let even = async (n: number): Promise<boolean> => n == 0 ? true : await odd(n - 1); let odd = async (n: number): Promise<boolean> => n == 0 ? false : await even(n - 1); return J([await even(4)]); } export async function main(): Promise<string> { return await run(); }"));

    [Fact]
    public async Task SelfReferenceInsideNestedClosure() =>
        Assert.Equal("6", await Run("export function main(): string { let sum = (n: number): number => { const step = () => n <= 0 ? 0 : n + sum(n - 1); return step(); }; return J([sum(3)]); }"));

    [Fact]
    public async Task RecursionInsideLoopIterations() =>
        Assert.Equal("1,2,6", await Run("export function main(): string { const out: number[] = []; for (let i = 1; i <= 3; i++) { let f = (n: number): number => n <= 1 ? 1 : n * f(n - 1); out.push(f(i)); } return J(out); }"));

    [Fact]
    public async Task ReassigningTheRecursiveVariableChangesTheRecursion() =>
        Assert.Equal("120,14", await Run("export function main(): string { let f = (n: number): number => n <= 1 ? 1 : n * f(n - 1); const a = f(5); f = (n: number): number => n + 9; return J([a, f(5)]); }"));

    [Fact]
    public async Task ExportedLetArrowIsCallableFromScript() =>
        Assert.Equal("7", await Run("export let h = (): number => 7; export function main(): string { return J([h()]); }"));

    private static async Task<T> Host<T>(string source, string function, params object[] args)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt49-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"), source);
            await using var runtime = await new TypeSharp.Hosting.TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName).BuildAsync();
            return await runtime.InvokeAsync<T>("app", function, args);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task HostInvokesExportedLetArrowByName() =>
        Assert.Equal(7d, await Host<double>("export let h = (): number => 7;", "h"));

    [Fact]
    public async Task HostInvokesExportedLetArrowWithArguments() =>
        Assert.Equal(11d, await Host<double>("export let add = (a: number, b: number): number => a + b;", "add", 5d, 6d));

    [Fact]
    public async Task HostCallsTheCurrentValueAfterReassignment() =>
        Assert.Equal(5d, await Host<double>("export let h = (): number => -1; export function swap(): void { h = (): number => 5; } swap(); ", "h"));

    [Fact]
    public async Task HostSeesReassignmentMadeByAnotherHostCall()
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt49-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"),
                "export let h = (): number => -1; export function swap(): void { h = (): number => 5; }");
            await using var runtime = await new TypeSharp.Hosting.TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName).BuildAsync();
            Assert.Equal(-1d, await runtime.InvokeAsync<double>("app", "h"));
            await runtime.InvokeAsync<object?>("app", "swap");
            Assert.Equal(5d, await runtime.InvokeAsync<double>("app", "h"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task HostInvokesExportedAsyncLetArrow() =>
        Assert.Equal(9d, await Host<double>("export let h = async (a: number): Promise<number> => a + 4;", "h", 5d));

    [Fact]
    public async Task HostInvokesExportedConstArrowStill() =>
        Assert.Equal(7d, await Host<double>("export const h = (): number => 7;", "h"));

    [Fact]
    public async Task CallingALetArrowBeforeItsInitialiserFailsWithoutHanging()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => Run("export function main(): string { const r = first(); let first = (): number => 1; return J([r]); }"));
        var script = Assert.IsType<TypeSharp.VM.Memory.TypeSharpScriptException>(error is TypeSharp.VM.Memory.TypeSharpScriptException ? error : error.InnerException ?? error);
        Assert.Equal("ReferenceError", script.ScriptClassName);
        Assert.Contains("Cannot access 'first' before initialization", script.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ObjectLiteralMethodRecursesThroughItsOwnVariable() =>
        Assert.Equal("120,120", await Run("export function main(): string { const o = { f: (n: number): number => n <= 1 ? 1 : n * o.f(n - 1) }; let p = { f: (n: number): number => n <= 1 ? 1 : n * p.f(n - 1) }; return J([o.f(5), p.f(5)]); }"));

    [Fact]
    public async Task ModuleLevelObjectLiteralMethodRecursesThroughItsOwnVariable() =>
        Assert.Equal("120", await Run("const o = { f: (n: number): number => n <= 1 ? 1 : n * o.f(n - 1) }; export function main(): string { return J([o.f(5)]); }"));

    [Fact]
    public async Task ArrayLiteralOfArrowsRecursesThroughItsOwnVariable() =>
        Assert.Equal("120", await Run("export function main(): string { const t: ((n: number) => number)[] = [(n: number): number => n <= 1 ? 1 : n * t[0](n - 1)]; return J([t[0](5)]); }"));
}
