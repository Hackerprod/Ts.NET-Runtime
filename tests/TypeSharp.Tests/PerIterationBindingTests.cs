using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using Xunit;

namespace TypeSharp.Tests;

/// <summary>RT-48: captured `let` bindings of a C-style for header get a fresh binding per iteration.</summary>
public sealed class PerIterationBindingTests
{
    private const string J = "function J(a: any[]): string { return a.join(\",\"); }\n";
    private const string Decl = "const fs: (() => number)[] = []; ";
    private const string Call = "return J(fs.map(f => f()));";

    private static Task<string> Run(string body) => Rt08Harness.Run<string>(J + body);

    private static Task<string> InMain(string statements) =>
        Run("export function main(): string { " + Decl + statements + " " + Call + " }");

    [Fact]
    public async Task BlockBodyClosures() =>
        Assert.Equal("0,1,2", await InMain("for (let i = 0; i < 3; i++) { fs.push(() => i); }"));

    [Fact]
    public async Task BracelessBodyClosures() =>
        Assert.Equal("0,1,2", await InMain("for (let i = 0; i < 3; i++) fs.push(() => i);"));

    [Fact]
    public async Task NestedLoopsWithDifferentNames() =>
        Assert.Equal("0,1,10,11", await InMain("for (let i = 0; i < 2; i++) { for (let j = 0; j < 2; j++) { fs.push(() => i * 10 + j); } }"));

    [Fact]
    public async Task NestedLoopsWithSameName() =>
        Assert.Equal("0,1|10,11,10,11", await Run("export function main(): string { const a: (() => number)[] = []; const b: (() => number)[] = []; for (let i = 0; i < 2; i++) { a.push(() => i); for (let i = 10; i < 12; i++) { b.push(() => i); } } return J(a.map(f => f())) + \"|\" + J(b.map(f => f())); }"));

    [Fact]
    public async Task SiblingLoopsWithSameName() =>
        Assert.Equal("0,1,0,1", await InMain("for (let i = 0; i < 2; i++) { fs.push(() => i); } for (let i = 0; i < 2; i++) { fs.push(() => i); }"));

    [Fact]
    public async Task TwoVariablesCopiedTogether() =>
        Assert.Equal("9,108,207", await InMain("for (let i = 0, j = 10; i < 3; i++) { fs.push(() => i * 100 + j); j--; }"));

    [Fact]
    public async Task ContinueAndBreak() =>
        Assert.Equal("0,2,3", await InMain("for (let i = 0; i < 6; i++) { if (i == 1) continue; if (i == 4) break; fs.push(() => i); }"));

    [Fact]
    public async Task LabelledContinue() =>
        Assert.Equal("0,1,10,11,20,21", await InMain("outer: for (let i = 0; i < 3; i++) { for (let j = 0; j < 3; j++) { if (j == 2) continue outer; fs.push(() => i * 10 + j); } }"));

    [Fact]
    public async Task ClosureMutatesItsOwnIteration() =>
        Assert.Equal("0,1,2,1,2,3", await Run("export function main(): string { " + Decl + "for (let i = 0; i < 3; i++) { fs.push(() => i++); } return J(fs.map(f => f()).concat(fs.map(f => f()))); }"));

    [Fact]
    public async Task ClosureAssignsBeforeNextIteration() =>
        Assert.Equal("10,21,32", await InMain("for (let i = 0; i < 30; i++) { const add = () => { i += 10; }; add(); fs.push(() => i); }"));

    [Fact]
    public async Task UpdateRunsOnTheNewCopy() =>
        Assert.Equal("1,3", await Run("export function main(): string { const out: number[] = []; for (let i = 0; i < 4; i++) { const f = () => { i++; }; f(); out.push(i); } return J(out); }"));

    [Fact]
    public async Task ClosureCreatedInCondition() =>
        Assert.Equal("0,1,2", await InMain("for (let k = 0; fs.push(() => k) > 0 && k < 2; k++) { }"));

    [Fact]
    public async Task TryInsideLoop() =>
        Assert.Equal("0,1,2", await InMain("for (let i = 0; i < 3; i++) { try { fs.push(() => i); } finally { } }"));

    [Fact]
    public async Task AsyncAwaitInsideLoop() =>
        Assert.Equal("0,1,2", await Run("async function run(): Promise<string> { " + Decl + "for (let i = 0; i < 3; i++) { await 1; fs.push(() => i); } " + Call + " } export async function main(): Promise<string> { return await run(); }"));

    [Fact]
    public async Task GeneratorYieldsClosuresReadLater() =>
        Assert.Equal("0,1,2", await Run("function* g(): Generator<() => number> { for (let i = 0; i < 3; i++) { yield () => i; } } export function main(): string { const it = g(); " + Decl + "for (let k = 0; k < 3; k++) { fs.push(it.next().value as () => number); } " + Call + " }"));

    [Fact]
    public async Task ModuleLevelLoop() =>
        Assert.Equal("0,1,2", await Run("const fs: (() => number)[] = []; for (let i = 0; i < 3; i++) { fs.push(() => i); } export function main(): string { return J(fs.map(f => f())); }"));

    [Fact]
    public async Task ArrayDestructuringHeader() =>
        Assert.Equal("0,1,2", await InMain("for (let [i, n] = [0, 3]; i < n; i++) { fs.push(() => i); }"));

    [Fact]
    public async Task ObjectDestructuringHeader() =>
        Assert.Equal("0,1,2", await InMain("for (let { i, n } = { i: 0, n: 3 }; i < n; i++) { fs.push(() => i); }"));

    [Fact]
    public async Task VarStaysShared() =>
        Assert.Equal("3,3,3", await InMain("for (var i = 0; i < 3; i++) { fs.push(() => i); }"));

    [Fact]
    public async Task ConstHeaderIsNotCopied() =>
        Assert.Equal("5,5", await InMain("for (const c = 5; fs.length < 2;) { fs.push(() => c); }"));

    [Fact]
    public async Task ForOfLetAndConstStayFresh() =>
        Assert.Equal("10,20,30,10,20,30", await Run("export function main(): string { " + Decl + "for (const x of [10, 20, 30]) { fs.push(() => x); } for (let y of [10, 20, 30]) { fs.push(() => y); } " + Call + " }"));

    [Fact]
    public async Task ForInStaysFresh() =>
        Assert.Equal("a,b", await Run("export function main(): string { const fs: (() => string)[] = []; const o: any = { a: 1, b: 2 }; for (const k in o) { fs.push(() => k); } return J(fs.map(f => f())); }"));

    [Fact]
    public async Task WhileBodyLetStaysFresh() =>
        Assert.Equal("0,2,4", await InMain("let n = 0; while (n < 6) { let c = n; fs.push(() => c); n += 2; }"));

    [Fact]
    public void LoopWithoutCapturedVariableEmitsNoBoxes()
    {
        Assert.Equal(0, CountBoxes("export function main(): number { let s = 0; for (let i = 0; i < 3; i++) { s += i; } return s; }"));
    }

    [Fact]
    public void CapturedLoopVariableEmitsDeclarationAndTwoCopies()
    {
        // Declaration box + copy after the initializer + copy in the iterator block.
        Assert.Equal(3, CountBoxes("export function main(): number { const fs: (() => number)[] = []; for (let i = 0; i < 3; i++) { fs.push(() => i); } return fs.length; }"));
    }

    private static int CountBoxes(string source)
    {
        var parser = new Parser(new Lexer(source, "loop.ts").Tokenize());
        var syntax = parser.Parse("loop.ts");
        Assert.Empty(parser.Diagnostics);
        var binder = new Binder();
        var bound = binder.Bind(syntax);
        Assert.False(binder.Diagnostics.HasErrors);
        var ir = new IRGenerator().Generate(bound);
        var main = ir.Functions.Single(f => f.Name.EndsWith("main"));
        return main.Blocks.SelectMany(b => b.Instructions).Count(i => i.Opcode == Opcode.NewObject);
    }
}
