using Xunit;

namespace TypeSharp.Tests;

// RT-57: overloads are TypeScript-style signatures plus ONE implementation. Signatures only type the call; every call
// reaches the implementation. Local (block-level) signatures used to be bound as bodyless functions that shadowed the
// real body, so `f(1)` returned null.
public sealed class OverloadTests
{
    private static Task<double> Body(string body) => Rt08Harness.Run<double>("export function main(): number { " + body + " }");

    [Fact]
    public async Task LocalOverloadedFunctionRuns() =>
        Assert.Equal(5, await Body("""
            function f(a: number): number;
            function f(a: string): number;
            function f(a: any): number { return 5; }
            return f(1);
            """));

    [Fact]
    public async Task LocalOverloadsDispatchByTypeofInImplementation() =>
        Assert.Equal(12, await Body("""
            function f(a: number): number;
            function f(a: string): number;
            function f(a: any): number { return typeof a === "string" ? 2 : 1; }
            return f(1) * 10 + f("s");
            """));

    [Fact]
    public async Task LocalOverloadWithDefaultedParameterRuns() =>
        // The RT-40 triple, inside main: f(undefined) used to compile and return null.
        Assert.Equal(3, await Body("""
            function f(x: number = 1): number;
            function f(x: string): number;
            function f(x: any = 1): number { return 3; }
            return f(undefined);
            """));

    [Fact]
    public async Task LocalOverloadsInsideIfAndSwitchBlocks() =>
        Assert.Equal(4, await Body("""
            let r = 0;
            const k = 1;
            if (k === 1) {
                function f(a: number): number;
                function f(a: string): number;
                function f(a: any): number { return 2; }
                r += f(1);
            }
            switch (k) {
                case 1: {
                    function g(a: number): number;
                    function g(a: string): number;
                    function g(a: any): number { return 2; }
                    r += g("s");
                    break;
                }
            }
            return r;
            """));

    [Fact]
    public async Task NestedLocalOverloadsInOtherFunction() =>
        Assert.Equal(7, await Rt08Harness.Run<double>("""
            function outer(): number {
                function inner(a: number): number;
                function inner(a: string): number;
                function inner(a: any): number { return 7; }
                return inner("x");
            }
            export function main(): number { return outer(); }
            """));

    [Fact]
    public async Task LocalOverloadsOfTheSameNameInTwoFunctions() =>
        Assert.Equal(12, await Rt08Harness.Run<double>("""
            function a(): number {
                function g(x: number): number;
                function g(x: string): number;
                function g(x: any): number { return 1; }
                return g(0);
            }
            function b(): number {
                function g(x: number): number;
                function g(x: string): number;
                function g(x: any): number { return 2; }
                return g("");
            }
            export function main(): number { return a() * 10 + b(); }
            """));

    [Fact]
    public async Task LocalArityOverloads() =>
        Assert.Equal(123, await Body("""
            function f(a: number): number;
            function f(a: number, b: number): number;
            function f(a: number, b?: number): number { return b === undefined ? a : a + b; }
            return f(100) + f(10, 13);
            """));

    [Fact]
    public async Task LocalOverloadsWithDifferentReturnTypes() =>
        Assert.Equal(8, await Body("""
            function f(a: number): number;
            function f(a: string): string;
            function f(a: any): any { return a; }
            const n: number = f(3);
            const s: string = f("hello");
            return n + s.length;
            """));

    [Fact]
    public async Task LocalOverloadsCalledBeforeTheDeclarationAreHoisted() =>
        Assert.Equal(11, await Body("""
            const r = f(1) + f("s");
            function f(a: number): number;
            function f(a: string): number;
            function f(a: any): number { return 5.5; }
            return r;
            """));

    [Fact]
    public async Task LocalOverloadsCaptureLaterAssignedVariables() =>
        Assert.Equal(15, await Body("""
            let k = 0;
            function f(a: number): number;
            function f(a: string): number;
            function f(a: any): number { return k + 10; }
            k = 5;
            return f(1);
            """));

    [Fact]
    public async Task LocalNonAdjacentSignatureStillRuns() =>
        Assert.Equal(6, await Body("""
            function f(a: number): number;
            const mid = 1;
            function f(a: string): number;
            function f(a: any): number { return 5 + mid; }
            return f("s");
            """));

    [Fact]
    public async Task LocalOverloadsMixWithModuleLevelOverloads() =>
        Assert.Equal(21, await Rt08Harness.Run<double>("""
            function f(a: number): number;
            function f(a: string): number;
            function f(a: any): number { return 1; }
            export function main(): number {
                function g(a: number): number;
                function g(a: string): number;
                function g(a: any): number { return 2; }
                return g(1) * 10 + f("s");
            }
            """));

    [Fact]
    public async Task LocalOverloadsInArrowsMethodsAndObjectMethods() =>
        Assert.Equal(135, await Rt08Harness.Run<double>("""
            class C {
                m(): number {
                    function f(a: number): number;
                    function f(a: string): number;
                    function f(a: any): number { return 100; }
                    return f(1);
                }
            }
            const arrow = (): number => {
                function f(a: number): number;
                function f(a: string): number;
                function f(a: any): number { return 30; }
                return f("s");
            };
            const o = {
                run(): number {
                    function f(a: number): number;
                    function f(a: string): number;
                    function f(a: any): number { return 5; }
                    return f(2);
                }
            };
            export function main(): number { return new C().m() + arrow() + o.run(); }
            """));

    [Fact]
    public async Task LocalSignatureAndImplementationOfTheSameShape() =>
        Assert.Equal(9, await Body("""
            function f(a: number): number;
            function f(a: number): number { return a * 3; }
            return f(3);
            """));

    [Fact]
    public async Task ModuleLevelOverloadWithDefaultedParameterRuns() =>
        Assert.Equal(3, await Rt08Harness.Run<double>("""
            function f(x: number = 1): number;
            function f(x: string): number;
            function f(x: any = 1): number { return 3; }
            export function main(): number { return f(undefined); }
            """));

    [Fact]
    public async Task OverloadsStillTypeTheCall()
    {
        Assert.Contains(Rt08Harness.Errors("""
            export function main(): number {
                function f(a: number): number;
                function f(a: string): number;
                function f(a: any): number { return 5; }
                return f(true);
            }
            """), e => e.Contains("No overload matches"));
    }

    private const string MissingImplementation = "Function implementation is missing or not immediately following the declaration";

    [Fact]
    public void ModuleLevelSignatureWithoutImplementationIsAnError() =>
        Assert.Single(Rt08Harness.Errors("""
            function f(x: number): number;
            export function main(): number { return 1; }
            """), e => e.Contains(MissingImplementation));

    [Fact]
    public void LocalSignatureWithoutImplementationIsAnError() =>
        Assert.Single(Rt08Harness.Errors("""
            export function main(): number {
                function f(x: number): number;
                function f(x: string): number;
                return 1;
            }
            """), e => e.Contains(MissingImplementation));

    [Fact]
    public void MissingImplementationInASwitchBlockIsAnError() =>
        Assert.Single(Rt08Harness.Errors("""
            export function main(): number {
                switch (1) { case 1: { function g(x: number): number; return 1; } }
                return 0;
            }
            """), e => e.Contains(MissingImplementation));

    [Fact]
    public void MissingImplementationIsReportedAtTheLastSignature()
    {
        var source = """
            function f(x: number): number;
            function f(x: string): number;
            export function main(): number { return 1; }
            """;
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(source, "t.ts").Tokenize());
        var syntax = parser.Parse("t.ts");
        var binder = new TypeSharp.Semantics.Binder.Binder();
        binder.Bind(syntax);
        var error = Assert.Single(binder.Diagnostics.All, d => d.Message == MissingImplementation);
        Assert.Equal(TypeSharp.Syntax.Diagnostics.DiagnosticCode.TS2391, error.Code);
        Assert.Equal(2, error.Location.Line);
    }

    [Fact]
    public async Task SignatureWithoutImplementationFailsTheBuildWithTheDiagnostic()
    {
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => Rt08Harness.Run<double>("""
            function f(x: number): number;
            export function main(): number { return f(1); }
            """));
        Assert.Contains(MissingImplementation, failure.ToString());
    }

    [Fact]
    public void ImplementationInTheSameScopeSatisfiesTheSignatures()
    {
        Assert.DoesNotContain(Rt08Harness.Errors("""
            function f(x: number): number;
            function f(x: string): number;
            function f(x: any): number { return 1; }
            export function main(): number { function g(x: number): number; function g(x: any): number { return 2; } return g(1); }
            """), e => e.Contains(MissingImplementation));
        // A body in another scope does not count: each scope needs its own implementation.
        Assert.Single(Rt08Harness.Errors("""
            function g(x: number): number { return 1; }
            export function main(): number { function g(x: number): number; return 1; }
            """), e => e.Contains(MissingImplementation));
    }

    [Fact]
    public void ClassMethodAndInterfaceSignaturesAreNotChecked() =>
        Assert.DoesNotContain(Rt08Harness.Errors("""
            interface I { m(x: number): number; m(x: string): number; }
            abstract class A { abstract m(x: number): number; }
            export function main(): number { return 1; }
            """), e => e.Contains(MissingImplementation));

    private const string DuplicateImplementation = "Duplicate function implementation 'f'";

    [Fact]
    public void ModuleLevelDuplicateImplementationIsADiagnosticNotAVerifierError() =>
        Assert.Single(Rt08Harness.Errors("""
            function f(): number { return 1; }
            function f(): number { return 2; }
            export function main(): number { return f(); }
            """), e => e == DuplicateImplementation);

    [Fact]
    public void LocalDuplicateImplementationIsAnError() =>
        Assert.Single(Rt08Harness.Errors("""
            export function main(): number {
                function f(): number { return 1; }
                function f(): number { return 2; }
                return f();
            }
            """), e => e == DuplicateImplementation);

    [Fact]
    public void DuplicateImplementationInASwitchBlockIsAnError() =>
        Assert.Single(Rt08Harness.Errors("""
            export function main(): number {
                switch (1) { case 1: { function f(): number { return 1; } function f(): number { return 2; } return f(); } }
                return 0;
            }
            """), e => e == DuplicateImplementation);

    [Fact]
    public async Task DuplicateImplementationFailsTheBuildWithTheDiagnostic()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => Rt08Harness.Run<double>("""
            function f(): number { return 1; }
            function f(): number { return 2; }
            export function main(): number { return f(); }
            """));
        Assert.Contains(DuplicateImplementation, failure.Message);
        Assert.DoesNotContain("Bytecode verification", failure.Message);
    }

    [Fact]
    public async Task SameNameInDifferentScopesIsNotADuplicate() =>
        Assert.Equal(123, await Rt08Harness.Run<double>("""
            function f(): number { return 100; }
            function other(): number { function f(): number { return 20; } return f(); }
            export function main(): number {
                let r = f() + other();
                { function f(): number { return 1; } r += f(); }
                { function f(): number { return 2; } r += f(); }
                return r;
            }
            """));

    [Fact]
    public void OverloadSignaturesPlusOneImplementationAreNotDuplicates() =>
        Assert.DoesNotContain(Rt08Harness.Errors("""
            function f(x: number): number;
            function f(x: string): number;
            function f(x: any): number { return 1; }
            export function main(): number { return f(1); }
            """), e => e.StartsWith("Duplicate function implementation"));
}
