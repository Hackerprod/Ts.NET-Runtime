using Xunit;

namespace TypeSharp.Tests;

// RT-51: comma operator in for headers, expression statements and parentheses.
public sealed class ForHeaderCommaTests
{
    private static Task<string> Run(string body) => Rt08Harness.Run<string>("export function main(): string {\n" + body + "\n}");

    [Fact]
    public async Task UpdateClauseWithTwoCounters() =>
        Assert.Equal("03;12;", await Run("let s = ''; for (let i = 0, j = 3; i < j; i++, j--) { s += i + '' + j + ';'; } return s;"));

    [Fact]
    public async Task UpdateClauseWithArbitraryExpressions() =>
        Assert.Equal("012|xxx", await Run("let s = ''; let t = ''; for (let i = 0; i < 3; i++, t += 'x') { s += i; } return s + '|' + t;"));

    [Fact]
    public async Task ExpressionInitialiserWithComma() =>
        Assert.Equal("5;4;3;", await Run("let i = 0; let j = 0; let s = ''; for (i = 0, j = 5; j > 2; i++, j--) { s += j + ';'; } return s;"));

    [Fact]
    public async Task ExpressionInitialiserSingleAssignment() =>
        Assert.Equal("012", await Run("let i = 9; let s = ''; for (i = 0; i < 3; i++) { s += i; } return s;"));

    [Fact]
    public async Task ContinueStillRunsTheUpdateClause() =>
        Assert.Equal("0:2:4", await Run("let s = ''; let n = 0; for (let i = 0; i < 4; i++, n++) { if (i % 2 == 1) continue; s += i + ':'; } return s + n;"));

    [Fact]
    public async Task ContinueCountsEveryIteration() =>
        Assert.Equal("4", await Run("let n = 0; for (let i = 0; i < 4; i++, n++) { if (i % 2 == 1) continue; } return '' + n;"));

    [Fact]
    public async Task PerIterationClosureCopiesStillWork() =>
        Assert.Equal("1,2,3", await Run("const fs: (() => number)[] = []; for (let i = 0, k = 0; i < 3; i++, k++) { fs.push(() => i + 1); } return fs.map(f => f()).join(',');"));

    [Fact]
    public async Task ClosureCreatedInTheUpdateClause() =>
        Assert.Equal("11,12,13", await Run("const fs: (() => number)[] = []; for (let i = 0, j = 10; i < 3; i++, fs.push(() => i + j)) { } return fs.map(f => f()).join(',');"));

    [Fact]
    public async Task ExpressionStatementComma() =>
        Assert.Equal("1,2,3", await Run("let a = 0; let b = 0; a = 1, b = 2; let c = 0; c = a + b, c = c; return a + ',' + b + ',' + c;"));

    [Fact]
    public async Task ConditionalBodyStatementComma() =>
        Assert.Equal("1,2", await Run("let a = 0; let b = 0; if (true) a = 1, b = 2; return a + ',' + b;"));

    [Fact]
    public async Task ParenthesisedCommaYieldsTheLastValue() =>
        Assert.Equal("2|3|4", await Run("let a = 1; const x = (1, 2); const y = (a++, a + 1); const z = (0, ((a, a + 2))); return x + '|' + y + '|' + z;"));

    [Fact]
    public async Task ParenthesisedCommaInConditions() =>
        Assert.Equal("3", await Run("let i = 0; while ((i++, i < 3)) { } return '' + i;"));

    [Fact]
    public async Task ParenthesisedCommaInSwitchAndCallArguments() =>
        Assert.Equal("one|3", await Run("let r = ''; switch ((0, 1)) { case 1: r = 'one'; break; default: r = 'other'; } const f = (n: number): number => n; return r + '|' + f((1, 3));"));

    [Fact]
    public async Task IndirectCallPattern() =>
        Assert.Equal("7", await Run("const f = (n: number): number => n + 1; return '' + (0, f)(6);"));

    [Fact]
    public async Task ArrowFunctionsAndCommasElsewhereUnchanged() =>
        Assert.Equal("3|2|1,2|2", await Run("const add = (a: number, b: number) => a + b; const o = { x: 1, y: 2 }; const arr = [1, 2]; return add(1, 2) + '|' + o.y + '|' + arr.join(',') + '|' + arr.length;"));

    [Fact]
    public async Task EvaluationOrderIsLeftToRight() =>
        Assert.Equal("abc|c", await Run("let log = ''; const t = (s: string): string => { log += s; return s; }; const v = (t('a'), t('b'), t('c')); return log + '|' + v;"));

    [Fact]
    public async Task ForVarHeaderStillCompilesAtModuleLevel()
    {
        Assert.Equal("3", await Rt08Harness.Run<string>("let s = 0; for (var i = 0; i < 3; i++) { s += i; }\nexport function main(): string { return '' + s; }"));
    }

    [Fact]
    public void ReturnAndThrowCommaStayUnsupported()
    {
        Assert.NotEmpty(Rt08Harness.Errors("export function f(): number { return 1, 2; }"));
        Assert.NotEmpty(Rt08Harness.Errors("export function f(): void { throw 1, 2; }"));
    }
}
