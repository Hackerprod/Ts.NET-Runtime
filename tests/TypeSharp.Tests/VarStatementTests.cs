using Xunit;

namespace TypeSharp.Tests;

// RT-51: function-scoped, hoisted `var`. Run results are compared against JavaScript semantics.
public sealed class VarStatementTests
{
    private static Task<string> Run(string source) => Rt08Harness.Run<string>(source);
    private static Task<string> InMain(string body) => Run("export function main(): string {\n" + body + "\n}");

    // ---- basics ----

    [Fact]
    public async Task DeclarationAndReassignment() =>
        Assert.Equal("3", await InMain("var x = 1; x = x + 2; return '' + x;"));

    [Fact]
    public async Task MultipleDeclarators() =>
        Assert.Equal("3", await InMain("var a = 1, b = 2; return '' + (a + b);"));

    [Fact]
    public async Task RedeclarationKeepsOneBinding() =>
        Assert.Equal("2", await InMain("var a = 1; var a = 2; return '' + a;"));

    [Fact]
    public async Task AnnotatedAndUninitialisedDeclarations() =>
        Assert.Equal("3", await InMain("var q: number; q = 3; return '' + q;"));

    [Fact]
    public async Task VisibleAfterTheBlockItWasDeclaredIn() =>
        Assert.Equal("5", await InMain("if (true) { var inner = 5; } return '' + inner;"));

    [Fact]
    public async Task HoistsOutOfSwitchTryCatchAndLoops() =>
        Assert.Equal("1,2,3,4", await InMain("""
            switch (1) { case 1: var s = 1; break; }
            try { var t = 2; } catch (e) { var u = 0; }
            let i = 0; while (i < 1) { var w = 3; i++; }
            do { var d = 4; } while (false);
            return s + ',' + t + ',' + w + ',' + d;
            """));

    [Fact]
    public async Task LoopVariableSurvivesTheLoop() =>
        Assert.Equal("3", await InMain("for (var i = 0; i < 3; i++) { } return '' + i;"));

    [Fact]
    public async Task ForOfAndForInVariablesSurviveTheLoop() =>
        Assert.Equal("3|b", await InMain("for (var v of [1, 2, 3]) { } const o = { a: 1, b: 2 }; for (var k in o) { } return v + '|' + k;"));

    // ---- one shared binding ----

    [Fact]
    public async Task ClosuresInLoopsShareTheBinding() =>
        Assert.Equal("3,3,3", await InMain("const fs: (() => number)[] = []; for (var i = 0; i < 3; i++) { fs.push(() => i); } return fs.map(f => f()).join(',');"));

    [Fact]
    public async Task LetClosuresStillCopyPerIteration() =>
        Assert.Equal("0,1,2", await InMain("const fs: (() => number)[] = []; for (let i = 0; i < 3; i++) { fs.push(() => i); } return fs.map(f => f()).join(',');"));

    [Fact]
    public async Task CapturedAndMutatedByAnArrow() =>
        Assert.Equal("3", await InMain("var n = 0; const inc = () => { n++; }; inc(); inc(); inc(); return '' + n;"));

    [Fact]
    public async Task FreshBindingPerCall() =>
        Assert.Equal("1,1", await Run("function f(): number { var n = 0; n++; return n; } export function main(): string { return f() + ',' + f(); }"));

    [Fact]
    public async Task NestedFunctionShadowsAndDoesNotLeak() =>
        Assert.Equal("1|2", await Run("function f(): number { var v = 2; return v; } export function main(): string { var v = 1; return v + '|' + f(); }"));

    // ---- hoisting: use before the declaration (R-51-1) ----

    [Fact]
    public async Task UseBeforeDeclarationSeesUndefinedNotAnOuterSymbol() =>
        Assert.Equal("undefined|2", await Run("var a = 1; function f(): string { const r: any = a; var a = 2; return String(r) + '|' + a; } export function main(): string { return f(); }"));

    [Fact]
    public async Task AssignmentBeforeDeclarationDoesNotTouchTheOuterSymbol() =>
        Assert.Equal("1|2", await Run("let a = 1; function f(): number { a = 7; var a = 2; return a; } export function main(): string { const r = f(); return a + '|' + r; }"));

    [Fact]
    public async Task NestedFunctionDeclaredBeforeTheVarUsesTheLocal() =>
        Assert.Equal("inner", await Run("const x = 'outer'; function f(): string { function g(): any { return x; } var x = 'inner'; return g(); } export function main(): string { return f(); }"));

    [Fact]
    public async Task UseBeforeDeclarationInALoopSeesThePreviousIteration() =>
        Assert.Equal("undefined,0,1", await InMain("const out: string[] = []; for (let k = 0; k < 3; k++) { out.push(String(z)); var z = k; } return out.join(',');"));

    [Fact]
    public async Task ReadThroughACapturedPathBeforeAssignmentIsUndefinedNotNull() =>
        Assert.Equal("undefined|true|8", await Run("""
            function f(): string {
              function g(): any { return z; }
              const r = g();
              var z = 8;
              return typeof r + '|' + (r === undefined) + '|' + g();
            }
            export function main(): string { return f(); }
            """));

    [Fact]
    public async Task ParameterNamedLikeTheVarIsReused() =>
        Assert.Equal("7|5", await Run("function f(a: number): number { var a; return a; } function g(a: number): number { var a = 5; return a; } export function main(): string { return f(7) + '|' + g(7); }"));

    [Fact]
    public async Task BareVarInALoopKeepsTheValue() =>
        Assert.Equal("xxx", await InMain("let s = ''; for (let i = 0; i < 3; i++) { var c = 'x'; var c; s += c; } return s;"));

    [Fact]
    public async Task VarHoldingARecursiveArrow() =>
        Assert.Equal("120", await InMain("var fact = (n: number): any => n <= 1 ? 1 : n * fact(n - 1); return '' + fact(5);"));

    // ---- clashes (R-51-4) ----

    [Theory]
    [InlineData("let a = 1; var a = 2;")]
    [InlineData("var a = 1; let a = 2;")]
    [InlineData("const a = 1; var a = 2;")]
    [InlineData("let a = 1; { var a = 2; }")]
    [InlineData("let i = 5; for (var i = 0; i < 2; i++) { }")]
    [InlineData("function a(): number { return 1; } var a = 2;")]
    [InlineData("class a { } var a = 2;")]
    public void ClashWithALexicalDeclarationIsAnError(string body)
    {
        var errors = Rt08Harness.Errors("export function main(): void {\n" + body + "\n}");
        Assert.Contains(errors, e => e.Contains("already been declared"));
    }

    [Theory]
    [InlineData("{ let a = 1; } var a = 2;")]
    [InlineData("{ let a = 1; } { var a = 2; }")]
    [InlineData("for (let i = 0; i < 1; i++) { } var i = 2;")]
    [InlineData("function g(): number { let a = 1; return a; } var a = 2;")]
    [InlineData("const g = (): number => { var a = 1; return a; }; var a = 2;")]
    public void LegalCombinationsAreStillAccepted(string body) =>
        Assert.Empty(Rt08Harness.Errors("export function main(): void {\n" + body + "\n}"));

    [Fact]
    public void RedeclarationWithADifferentTypeIsAnError() =>
        Assert.Contains(Rt08Harness.Errors("export function main(): void { var a = 1; var a = 'x'; }"), e => e.Contains("same type"));

    // ---- destructuring (R-51-6) ----

    [Theory]
    [InlineData("var [a, b] = [1, 2];")]
    [InlineData("var { a } = { a: 1 };")]
    [InlineData("if (true) { var [a] = [1]; }")]
    public void VarDestructuringIsRejectedClearly(string body) =>
        Assert.Contains(Rt08Harness.Errors("export function main(): void {\n" + body + "\n}"), e => e.Contains("'var' destructuring is not supported"));

    // ---- other function kinds ----

    [Fact]
    public async Task ArrowFunctionsMethodsConstructorsAndGetters() =>
        Assert.Equal("1|2|3|4", await Run("""
            class C {
              x: number = 0;
              constructor() { var c = 3; this.x = c; }
              m(): number { var m = 2; return m; }
              get g(): number { var g = 4; return g; }
            }
            export function main(): string {
              const f = (): number => { var a = 1; return a; };
              const c = new C();
              return f() + '|' + c.m() + '|' + c.x + '|' + c.g;
            }
            """));

    [Fact]
    public async Task DerivedConstructorWithAVarAfterSuper() =>
        Assert.Equal("3", await Run("""
            class A { v: number; constructor(v: number) { this.v = v; } }
            class B extends A { constructor() { super(1); var k = 2; this.v += k; } }
            export function main(): string { return '' + new B().v; }
            """));

    [Fact]
    public async Task GeneratorKeepsTheVarAcrossYield() =>
        Assert.Equal("1,2", await Run("""
            function* g(): any { var n = 1; yield n; n++; yield n; }
            export function main(): string { const it = g(); const a = it.next().value; const b = it.next().value; return a + ',' + b; }
            """));

    [Fact]
    public async Task AsyncFunctionKeepsTheVarAcrossAwait() =>
        Assert.Equal("5", await Run("""
            async function f(): Promise<number> { var n = 2; n += await Promise.resolve(3); return n; }
            export async function main(): Promise<string> { return '' + await f(); }
            """));

    // ---- module level ----

    [Fact]
    public async Task ModuleLevelVarBehavesLikeALetGlobal() =>
        Assert.Equal("3", await Run("var g = 1; g = g + 2;\nexport function main(): string { return '' + g; }"));

    [Fact]
    public async Task ExportedModuleLevelVar() =>
        Assert.Equal("5", await Run("export var e = 5;\nexport function main(): string { return '' + e; }"));

    [Fact]
    public async Task ModuleLevelForVarHeaderKeepsCompiling()
    {
        Assert.Equal("3", await Run("let s = 0; for (var i = 0; i < 3; i++) { s += i; }\nexport function main(): string { return '' + s; }"));
        Assert.Equal("1,2,3", await Run("const o: number[] = []; for (var i = 1, j = 3; i <= j; i++) { o.push(i); }\nexport function main(): string { return o.join(','); }"));
    }

    [Theory]
    [InlineData("if (true) { var q = 1; }")]
    [InlineData("{ var q = 1; }")]
    [InlineData("try { var q = 1; } catch (e) { }")]
    [InlineData("for (let i = 0; i < 1; i++) { var q = 1; }")]
    [InlineData("for (var v of [1]) { }")]
    public void NestedModuleLevelVarIsADiagnostic(string source) =>
        Assert.Contains(Rt08Harness.Errors(source + "\nexport function main(): string { return ''; }"), e => e.Contains("'var' is not supported inside a nested statement"));

    // ---- `var` stays usable as a name (R-51-3) ----

    [Fact]
    public async Task VarIsStillAPropertyAndMemberName() =>
        Assert.Equal("1|2|3|4", await Run("""
            class K { var: number = 3; static mk(): K { return new K(); } }
            export function main(): string {
              const o = { var: 1 };
              const p: any = { var: 0 };
              p.var = 2;
              return o.var + '|' + p.var + '|' + K.mk().var + '|' + (o.var + K.mk().var);
            }
            """));

    [Fact]
    public async Task VarAsAnObjectKeyAfterAComma() =>
        Assert.Equal("a1b2", await Run("export function main(): string { const o = { a: 1, var: 2 }; return 'a' + o.a + 'b' + o.var; }"));
}
