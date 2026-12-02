using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-62: a derived class without its own constructor forwards its arguments to the base
// constructor (`constructor(...base params) { super(...); <initializers> }`), whatever the base is.
public sealed class DerivedConstructorForwardingTests
{
    private static Task<string> Run(string source) => RunAsync(("app.ts", source));
    private static Task<string?> Error(string source) => BuildErrorAsync(("app.ts", source));

    [Fact]
    public async Task BaseConstructorArgumentsReachTheBase()
    {
        Assert.Equal("5", await Run("""
            class A { constructor(public x: number) {} }
            class B extends A {}
            export function run(): string { return String(new B(5).x); }
            """));
    }

    [Fact]
    public async Task ZeroAndManyArgumentsAndParameterPropertiesForward()
    {
        Assert.Equal("1|5,2|347", await Run("""
            class Z { v: number = 1; }
            class ZB extends Z {}
            class P { constructor(public x: number, public y: number) { } }
            class PB extends P { }
            class M { total: number; constructor(a: number, b: number, c: number) { this.total = a * 100 + b * 10 + c; } }
            class MB extends M {}
            export function run(): string {
                const p = new PB(5, 2);
                return new ZB().v + "|" + p.x + "," + p.y + "|" + new MB(3, 4, 7).total;
            }
            """));
    }

    [Fact]
    public async Task OptionalAndDefaultParametersForward()
    {
        Assert.Equal("4|a|b:2", await Run("""
            class A { r: string; constructor(a: number, b?: number, public c: string = "x") { this.r = a + ""; } }
            class B extends A {}
            class D { s: string; constructor(a: string, b: number = 2) { this.s = a + ":" + b; } }
            class DB extends D {}
            export function run(): string {
                const x = new B(4);
                const y = new B(4, 1, "a");
                return x.r + "|" + y.c + "|" + new DB("b").s;
            }
            """));
    }

    [Fact]
    public async Task InitialisersRunInDeclarationOrderAcrossThreeLevels()
    {
        Assert.Equal("a-field,a-ctor,b-field,c-field,|7", await Run("""
            let log = "";
            function mark(s: string): number { log += s + ","; return 7; }
            class A { fa: number = mark("a-field"); constructor(public n: number) { mark("a-ctor"); } }
            class B extends A { fb: number = mark("b-field"); }
            class C extends B { fc: number = mark("c-field"); }
            export function run(): string { const c = new C(7); return log + "|" + c.n; }
            """));
    }

    [Fact]
    public async Task ThreeLevelsAllWithoutConstructorsForward()
    {
        Assert.Equal("1,7,3", await Run("""
            class A { constructor(public a: number, public b: number = 2) {} }
            class B extends A { y: number = 7; }
            class C extends B { z: number = 3; }
            export function run(): string { const c = new C(1); return c.a + "," + c.y + "," + c.z; }
            """));
    }

    [Fact]
    public async Task BaseWithoutAnyConstructorStillCompilesAndRuns()
    {
        Assert.Equal("9,9", await Run("""
            class A { v: number = 9; }
            class B extends A {}
            class P {}
            class Q extends P {}
            export function run(): string { new Q(); return new B().v + "," + new B().v; }
            """));
    }

    [Fact]
    public async Task BaseFieldInitialisersRunForDerivedWithoutConstructor()
    {
        Assert.Equal("1,2", await Run("""
            class A { y: number = 1; }
            class B extends A { x: number = 2; }
            export function run(): string { const b = new B(); return b.y + "," + b.x; }
            """));
    }

    [Fact]
    public async Task DerivedFieldInitialisersNowRunTheBaseConstructor()
    {
        // Z-D3 behaviour change: `class B extends A { x = 1 }` used to skip the constructor of A.
        Assert.Equal("5,1", await Run("""
            class A { constructor(public p: number) {} }
            class B extends A { x: number = 1; }
            export function run(): string { const b = new B(5); return b.p + "," + b.x; }
            """));
    }

    [Fact]
    public async Task DerivedDeclaredBeforeBaseWithExplicitConstructor()
    {
        Assert.Equal("8,3", await Run("""
            class C extends B {}
            class B extends A {}
            class A { constructor(public p: number, public q: number) {} }
            export function run(): string { const c = new C(8, 3); return c.p + "," + c.q; }
            """));
    }

    [Fact]
    public async Task DerivedDeclaredBeforeABaseWhoseOnlyConstructorIsTheInitialiserOne()
    {
        Assert.Equal("1,2", await Run("""
            class C extends B {}
            class B extends A { x: number = 1; }
            class A { y: number = 2; }
            export function run(): string { const c = new C(); return c.x + "," + c.y; }
            """));
        Assert.Equal("1,2", await Run("""
            class B extends A { x: number = 1; }
            class A { y: number = 2; }
            export function run(): string { const b = new B(); return b.x + "," + b.y; }
            """));
    }

    [Fact]
    public async Task NewBeforeTheClassDeclarationSeesTheForwardedConstructor()
    {
        Assert.Equal("5", await Run("""
            export function run(): string { return String(new B(5).x); }
            class B extends A {}
            class A { constructor(public x: number) {} }
            """));
    }

    [Fact]
    public async Task AbstractBaseForwards()
    {
        Assert.Equal("9", await Run("""
            abstract class A { constructor(public v: number) {} abstract f(): number; }
            class B extends A { f(): number { return this.v; } }
            export function run(): string { return String(new B(9).f()); }
            """));
    }

    [Fact]
    public async Task ExplicitSuperIntoAConstructorLessMiddleClassForwards()
    {
        Assert.Equal("2", await Run("""
            class A { constructor(public x: number) {} }
            class B extends A {}
            class C extends B { constructor(n: number) { super(n + 1); } }
            export function run(): string { return String(new C(1).x); }
            """));
    }

    [Fact]
    public async Task ClassValueAndInstanceofWork()
    {
        Assert.Equal("3|true|true", await Run("""
            class A { constructor(public x: number) {} }
            class B extends A {}
            export function run(): string {
                const f = B;
                const o = new f(3);
                return o.x + "|" + (o instanceof B) + "|" + (o instanceof A);
            }
            """));
    }

    [Fact]
    public async Task LiteralArgumentsAreTypedByTheForwardedParameters()
    {
        Assert.Equal("1|3", await Run("""
            interface P { a: number }
            class A { constructor(public p: P, public xs: number[]) {} }
            class B extends A {}
            export function run(): string { const b = new B({ a: 1 }, [1, 2, 3]); return b.p.a + "|" + b.xs.length; }
            """));
    }

    [Fact]
    public async Task StaticMembersAndAccessorsStillWork()
    {
        Assert.Equal("10|6", await Run("""
            class A { static n: number = 10; constructor(public x: number) {} get double(): number { return this.x * 2; } }
            class B extends A {}
            export function run(): string { return B.n + "|" + new B(3).double; }
            """));
    }

    [Fact]
    public async Task WrongArityOnAConstructorLessDerivedClassIsACompileError()
    {
        var missing = await Error("""
            class A { constructor(public x: number) {} }
            class B extends A {}
            export function run(): string { return String(new B().x); }
            """);
        Assert.Contains("Expected 1 argument(s) but got 0", missing);
        var extra = await Error("""
            class A { constructor(public x: number) {} }
            class B extends A {}
            export function run(): string { return String(new B(1, 2).x); }
            """);
        Assert.Contains("Expected 1 argument(s) but got 2", extra);
    }

    [Fact]
    public async Task WrongArgumentTypeOnAConstructorLessDerivedClassIsACompileError()
    {
        Assert.NotNull(await Error("""
            class A { constructor(public x: number) {} }
            class B extends A {}
            export function run(): string { return String(new B("s").x); }
            """));
    }

    [Fact]
    public async Task ErrorSubclassesKeepTheirBehaviour()
    {
        Assert.Equal("m|7:boom|true", await Run("""
            class E extends Error {}
            class Failure extends Error { constructor(public code: number, msg: string) { super(msg); } }
            class NF extends Failure {}
            export function run(): string {
                const nf = new NF(7, "boom");
                return new E("m").message + "|" + nf.code + ":" + nf.message + "|" + (nf instanceof Failure);
            }
            """));
    }

    [Fact]
    public async Task ErrorLineageWithARestParameterConstructorKeepsCompiling()
    {
        // RT-12b behaviour, unchanged: the rest-parameter diagnostic only applies to non-Error bases.
        Assert.Null(await Error("""
            class F extends Error { constructor(...a: string[]) { super(a.join("-")); } }
            class G extends F {}
            export function run(): string {
                try { throw new G("a", "b"); } catch (e) { return (e as Error).message; }
            }
            """));
        Assert.Null(await Error("""
            class F extends Error { constructor(public code: number, ...a: string[]) { super(a.join("-")); } }
            class G extends F {}
            export function run(): string { return String(new G(7, "a", "b").code); }
            """));
    }

    [Fact]
    public async Task RestParameterOnANonErrorBaseNeedsAnExplicitConstructor()
    {
        var message = await Error("""
            class A { constructor(...xs: number[]) {} }
            class B extends A {}
            export function run(): string { return "x"; }
            """);
        Assert.Contains("Class 'B' needs an explicit constructor: the base constructor has a rest parameter", message);
    }

    [Fact]
    public async Task ExplicitDerivedConstructorOverARestBaseIsNotDiagnosed()
    {
        Assert.Null(await Error("""
            class A { constructor(...xs: number[]) {} }
            class B extends A { constructor() { super(1); } }
            export function run(): string { return "x"; }
            """));
    }

    [Fact]
    public async Task BaseFromAnotherModuleAndAChainAcrossThreeModules()
    {
        Assert.Equal("5,2|true|9,3,1", await RunAsync(
            ("a.ts", "export class A { constructor(public x: number, public y: number = 2) {} }"),
            ("b.ts", """
                import { A } from "./a";
                export class B extends A {}
                """),
            ("c.ts", """
                import { B } from "./b";
                export class C extends B { z: number = 1; }
                """),
            ("app.ts", """
                import { A } from "./a";
                import { B } from "./b";
                import { C } from "./c";
                export function run(): string {
                    const b = new B(5);
                    const c = new C(9, 3);
                    return b.x + "," + b.y + "|" + (b instanceof A) + "|" + c.x + "," + c.y + "," + c.z;
                }
                """)));
    }

    [Fact]
    public async Task SameNamedConstructorLessDerivedClassesInTwoModulesAreRejectedLikeAnyOtherSameNamedClass()
    {
        // The forwarding constructor is a real `Config::.ctor`. Two modules sharing that name link to
        // one of them (measured: both `new Config(n).v` give undefined), so the RT-30 validator rejects
        // the pair. Before RT-62 such classes had no members and were accepted, but the base
        // constructor never ran for them.
        var message = await BuildErrorAsync(
            ("base.ts", "export class Base { constructor(public v: number) {} }"),
            ("one.ts", """
                import { Base } from "./base";
                class Config extends Base {}
                export function one(): number { return new Config(1).v; }
                """),
            ("two.ts", """
                import { Base } from "./base";
                class Config extends Base {}
                export function two(): number { return new Config(2).v; }
                """),
            ("app.ts", """
                import { one } from "./one";
                import { two } from "./two";
                export function run(): string { return one() + "|" + two(); }
                """));
        Assert.Contains("Class 'Config' is declared in both", message);
    }

    [Fact]
    public async Task LocalAndExpressionClassesForward()
    {
        Assert.Equal("4|6", await Run("""
            class A { constructor(public x: number) {} }
            export function run(): string {
                class L extends A {}
                const E = class extends A {};
                return new L(4).x + "|" + new E(6).x;
            }
            """));
    }
}
