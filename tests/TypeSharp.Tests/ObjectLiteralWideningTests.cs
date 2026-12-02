using Xunit;

namespace TypeSharp.Tests;

// RT-60: a mutable property of an untyped object literal widens a fresh literal, so `{ n: 0 }` has
// `n: int32` (not the literal type `0`) and can be reassigned. An integer literal widens to int32 like the
// elements of `[1, 2]` (a `let x = 0` is float64, which is NOT what an object field does). `as const` keeps the
// literals and makes the properties readonly. The limitations of the int32 rule are pinned here on purpose so a
// later change (RT-60b) is deliberate.
public sealed class ObjectLiteralWideningTests
{
    private static Task<string> Run(string source) =>
        Rt08Harness.Run<string>("function J(a: any[]): string { return a.join(\",\"); }\n" + source);

    [Fact]
    public async Task IntegerStringBoolBigintAndFloatPropertiesAreAssignable()
    {
        Assert.Equal("5,y,false,7,2.5,-3,1", await Run("""
            export function main(): string {
                const o = { n: 0, s: "x", b: true, g: 1n, f: 1.5, neg: -1, t: `t` };
                o.n = 5; o.s = "y"; o.b = false; o.g = 7n; o.f = 2.5; o.neg = -3; o.t = "u";
                const w = { c: 0 }; w.c++;
                return J([o.n, o.s, o.b, o.g, o.f, o.neg, w.c]);
            }
            """));
    }

    [Fact]
    public async Task NestedArrayOfObjectsSpreadTernaryAndGenericId()
    {
        Assert.Equal("3,x2,4,9,5,7,8", await Run("""
            function id<T>(v: T): T { return v; }
            export function main(): string {
                const nested = { a: { n: 0 }, k: "x" };
                nested.a.n = 3; nested.k = "x2";
                const list = [{ n: 0 }, { n: 1 }];
                list[0].n = 4;
                const base = { a: 1 };
                const sp = { ...base, m: 1 };
                sp.m = 9;
                const c = true;
                const t = { n: c ? 1 : 2 };
                t.n = 5;
                const g = id({ n: 0 });
                g.n = 7;
                const loop = { running: true, i: 0 };
                loop.i = 8;
                return J([nested.a.n, nested.k, list[0].n, sp.m, t.n, g.n, loop.i]);
            }
            """));
    }

    [Fact]
    public async Task ReassigningTheWholeObjectKeepsWorking()
    {
        Assert.Equal("1.5,2", await Run("""
            export function main(): string {
                let o = { n: 0 };
                const first = o;
                o = { n: 1.5 };
                const a = o.n;
                o.n = 2;
                return J([a, o.n]);
            }
            """));
    }

    [Fact]
    public async Task ClassInitialiserFunctionReturnAndSatisfies()
    {
        Assert.Equal("6,9,3", await Run("""
            class K { box = { n: 0 }; }
            function make() { return { n: 1 }; }
            export function main(): string {
                const k = new K(); k.box.n = 6;
                const m = make(); m.n = 9;
                const s = { n: 2 } satisfies { n: number };
                s.n = 3;
                return J([k.box.n, m.n, s.n]);
            }
            """));
    }

    [Fact]
    public async Task RuntimeFieldTypesAreUnchanged()
    {
        // Types only: the carriers stay int32 / string / bool, so values print as before.
        Assert.Equal("4006,Join,true", await Run("""
            interface Route { requestId: int32; }
            function on(route: Route): int32 { return route.requestId; }
            const Routes = { Join: { requestId: 4006 } };
            export function main(): string {
                return J([on(Routes.Join), "Join", Routes.Join.requestId === 4006]);
            }
            """));
    }

    [Fact]
    public void OtherPathsAreUnchanged()
    {
        // Declared interface keeps its literal union and accepts any member.
        Assert.Empty(Rt08Harness.Errors("""
            interface S { k: "a" | "b"; }
            const s: S = { k: "a" };
            s.k = "b";
            """));
        // A const stays a literal; a read of a variable is not fresh.
        Assert.Empty(Rt08Harness.Errors("""
            const k = "a";
            const o = { v: 1 };
            const q: "a" = k;
            """));
        // Discriminated union literal still picks its member through the contextual type.
        Assert.Empty(Rt08Harness.Errors("""
            interface A { kind: "a"; x: number; }
            interface B { kind: "b"; y: string; }
            type U = A | B;
            const u: U = { kind: "a", x: 1 };
            function f(v: U): string { return v.kind; }
            f({ kind: "b", y: "z" });
            """));
        // An untyped literal passed to a discriminated union stays lenient (Object -> interface compatibility).
        Assert.Empty(Rt08Harness.Errors("""
            interface A { kind: "a"; x: number; }
            interface B { kind: "b"; y: string; }
            type U = A | B;
            function f(v: U): string { return v.kind; }
            const o = { kind: "a", x: 1 };
            f(o);
            """));
    }

    [Fact]
    public void ShorthandOfAConstStringKeepsItsLiteral()
    {
        // Documented limit: a const initialised from a literal and a const declared with a literal type are
        // indistinguishable, so `{ s }` stores the literal type and a later write is rejected.
        Assert.NotEmpty(Rt08Harness.Errors("""
            const s = "a";
            const o = { s };
            o.s = "b";
            """));
    }

    [Fact]
    public async Task AsConstKeepsLiteralsAndIsReadonlyNestedAndInArrays()
    {
        Assert.Equal("1,a,2,b", await Run("""
            const C = { n: 1, s: "a", nested: { d: 2 }, list: [{ w: "b" }] } as const;
            export function main(): string {
                return J([C.n, C.s, C.nested.d, C.list[0].w]);
            }
            """));
        var assign = Rt08Harness.Errors("const C = { n: 0 } as const; C.n = 1;");
        Assert.Contains(assign, e => e.Contains("readonly"));
        Assert.Contains(Rt08Harness.Errors("const C = { a: { n: 0 } } as const; C.a.n = 1;"), e => e.Contains("readonly"));
        Assert.NotEmpty(Rt08Harness.Errors("const C = { n: 0 } as const; const x: 1 = C.n; const y: 2 = C.n;"));
        Assert.Empty(Rt08Harness.Errors("const C = { n: 0 } as const; const x: 0 = C.n;"));
    }

    [Fact]
    public void AsConstOnAnArrayOfObjectsKeepsTheLiterals()
    {
        // Base kept the literal; the object-literal change must not widen it.
        Assert.NotEmpty(Rt08Harness.Errors("const o = [{ k: \"a\" }] as const; const y: \"b\" = o[0].k;"));
        Assert.Empty(Rt08Harness.Errors("const o = [{ k: \"a\" }] as const; const y: \"a\" = o[0].k;"));
    }

    [Fact]
    public void TypeAssertionsAreNotWidened()
    {
        // `v as "a" | "b"` states the type, so the property keeps it and "c" is still rejected (as on base).
        Assert.NotEmpty(Rt08Harness.Errors("const v: string = \"a\"; const o = { k: v as \"a\" | \"b\" }; o.k = \"c\";"));
        Assert.Empty(Rt08Harness.Errors("const v: string = \"a\"; const o = { k: v as \"a\" | \"b\" }; o.k = \"b\";"));
        Assert.NotEmpty(Rt08Harness.Errors("const o = { k: \"a\" as const }; o.k = \"b\";"));
    }

    [Fact]
    public void AnUntypedLiteralIsAcceptedByAPlainLiteralUnionFieldKnownLeniency()
    {
        // String fields are leniently assignable to a literal union, so an untyped { k: "z" } now reaches S.
        Assert.Empty(Rt08Harness.Errors("interface S { k: \"a\" | \"b\"; } function f(s: S) {} const o = { k: \"z\" }; f(o);"));
    }

    // ---- limitations of the int32 rule (RT-60b): all of these are compile errors that name int32 ----

    [Theory]
    [InlineData("o.n = 2.5;")]
    [InlineData("o.n = Date.now();")]
    [InlineData("o.n = Math.floor(1.5);")]
    [InlineData("o.n /= 2;")]
    [InlineData("o.n = o.n / 2;")]
    [InlineData("o.n = parseInt(\"5\");")]
    [InlineData("let a = 3; o.n = a * 2;")]
    [InlineData("function p(x: number) { o.n = x; }")]
    public void NumberValuesCannotBeStoredInAnInt32FieldYet(string statement)
    {
        var errors = Rt08Harness.Errors("const o = { n: 0 };\n" + statement);
        Assert.Contains(errors, e => e.Contains("int32"));
    }

    [Theory]
    [InlineData("o.n = 4;")]
    [InlineData("o.n++;")]
    [InlineData("o.n += 2;")]
    [InlineData("o.n *= 2;")]
    [InlineData("o.n = [1, 2].length;")]
    [InlineData("o.n = true ? 5 : 6;")]
    public void Int32ValuesStillWork(string statement)
    {
        Assert.Empty(Rt08Harness.Errors("const o = { n: 0 };\n" + statement));
    }

    [Fact]
    public void DeclaredNumberTypeIsTheWorkaround()
    {
        Assert.Empty(Rt08Harness.Errors("const o: { last: number } = { last: 0 }; o.last = Date.now(); o.last = 2.5;"));
    }

    [Fact]
    public async Task Int32FieldArithmeticStillWrapsAtTheBoundary()
    {
        // Pre-existing int32 behaviour, pinned so that moving to number (RT-60b) is a deliberate change:
        // JS would print 2147483648 and 10000000000.
        Assert.Equal("-2147483648,1410065408", await Run("""
            export function main(): string {
                const a = { n: 2147483647 };
                a.n++;
                const b = { n: 100000 };
                b.n = b.n * b.n;
                return J([a.n, b.n]);
            }
            """));
    }

    [Fact]
    public async Task AliasingThroughAWiderParameterTruncatesKnownIssue()
    {
        // Known issue (RT-60b): an Object is compatible with `{ n: number }`, so the callee can store a float
        // into the int32 slot and int32 opcodes then read it truncated. JS prints 3.5,3.5,5 here.
        Assert.Equal("3,3,4", await Run("""
            function g(p: { n: number }): void { p.n = 2.5; }
            export function main(): string {
                const o = { n: 0 };
                g(o);
                const a = o.n + 1;
                o.n++;
                return J([a, o.n, o.n * 2 - 2]);
            }
            """));
    }
}
