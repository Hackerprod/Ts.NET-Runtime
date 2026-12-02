using Xunit;

namespace TypeSharp.Tests;

// RT-10a: narrowing of property paths (`this.x`, `a.b.c`), truthiness, `!`, loops,
// ternaries and `typeof`, keyed by symbol identity, with a silent narrowing probe.
public sealed class NarrowingPropertyPathTests
{
    private const string Prelude = """
        class L { members: number = 3; tag: string = "t"; }
        class Holder { lobby: L | null = null; }
        class Outer { h: Holder = new Holder(); }
        function J(a: any[]): string { return a.join(","); }

        """;

    private static Task<string> Run(string source) => Rt08Harness.Run<string>(Prelude + source);

    private static List<string> Errors(string source) => Rt08Harness.Errors(Prelude + source);

    [Fact]
    public async Task ThisFieldNotNullCheckNarrowsInIf()
    {
        Assert.Equal("3,-1", await Run("""
            class C {
                lobby: L | null = null;
                a(): number { if (this.lobby !== null) { return this.lobby.members; } return -1; }
            }
            export function main(): string {
                const c = new C();
                const first = c.a();
                c.lobby = new L();
                return J([c.a(), first]);
            }
            """));
    }

    [Fact]
    public async Task LooseAndUndefinedComparisonsNarrow()
    {
        Assert.Equal("3,3,3,-1", await Run("""
            class C {
                lobby: L | null | undefined = undefined;
                a(): number { if (this.lobby != null) { return this.lobby.members; } return -1; }
                b(): number { if (this.lobby !== undefined && this.lobby !== null) { return this.lobby.members; } return -1; }
                c(): number { if (null != this.lobby) { return this.lobby.members; } return -1; }
            }
            export function main(): string {
                const c = new C();
                const none = c.a();
                c.lobby = new L();
                return J([c.a(), c.b(), c.c(), none]);
            }
            """));
    }

    [Fact]
    public async Task LocalAndParamTruthinessNarrows()
    {
        Assert.Equal("3,0,3,-3", await Run("""
            function g(l: L | null): number { if (!l) return 0; return l.members; }
            function h(l: L | null): number { if (l) { return l.members; } return -3; }
            export function main(): string {
                const c = new Holder();
                c.lobby = new L();
                const local = c.lobby;
                let viaLocal: number = -3;
                if (local) viaLocal = local.members;
                return J([g(new L()), g(null), viaLocal, h(null)]);
            }
            """));
    }

    [Fact]
    public async Task DoubleNegationAndNotNarrowTheRightBranch()
    {
        Assert.Equal("3,-1,3", await Run("""
            function a(l: L | null): number { if (!!l) { return l.members; } return -1; }
            function b(l: L | null): number { if (!l) { return -1; } else { return l.members; } }
            export function main(): string { return J([a(new L()), a(null), b(new L())]); }
            """));
    }

    [Fact]
    public async Task TernaryOnThisFieldNarrows()
    {
        Assert.Equal("-5,3", await Run("""
            class C {
                lobby: L | null = null;
                e(): number { return this.lobby ? this.lobby.members : -5; }
            }
            export function main(): string {
                const c = new C();
                const none = c.e();
                c.lobby = new L();
                return J([none, c.e()]);
            }
            """));
    }

    [Fact]
    public async Task WhileConditionNarrowsBody()
    {
        Assert.Equal("3,0", await Run("""
            class C {
                lobby: L | null = null;
                f(): number { let s = 0; while (this.lobby) { s += this.lobby.members; break; } return s; }
            }
            export function main(): string {
                const c = new C();
                const none = c.f();
                c.lobby = new L();
                return J([c.f(), none]);
            }
            """));
    }

    [Fact]
    public async Task ForConditionNarrowsBody()
    {
        Assert.Empty(Errors("""
            function f(l: L | null): number {
                let s = 0;
                for (let i = 0; l !== null && i < 2; i++) { s += l.members; }
                return s;
            }
            """));
    }

    [Fact]
    public async Task MemberChainTruthinessNarrows()
    {
        Assert.Equal("3,-1", await Run("""
            function f(o: Outer): number { if (o.h.lobby) { return o.h.lobby.members; } return -1; }
            export function main(): string {
                const o = new Outer();
                const none = f(o);
                o.h.lobby = new L();
                return J([f(o), none]);
            }
            """));
    }

    [Fact]
    public async Task LogicalOperatorsNarrowPaths()
    {
        Assert.Equal("3,-1,3,7", await Run("""
            class C {
                lobby: L | null = null;
                a(): number { if (this.lobby && this.lobby.members > 1) { return this.lobby.members; } return -1; }
                b(): number { if (!this.lobby || this.lobby.members < 0) { return -1; } else { return this.lobby.members; } }
                d(): number { return (this.lobby ?? new L()).members + 4; }
            }
            export function main(): string {
                const c = new C();
                const none = c.a();
                c.lobby = new L();
                return J([c.a(), none, c.b(), c.d()]);
            }
            """));
    }

    [Fact]
    public void FalsyPrimitivesStayPossibleOnTheFalseBranch()
    {
        var errors = Errors("""
            function bad(x: number | null): number { if (x) { return x; } return x; }
            """);
        Assert.Single(errors);
    }

    [Fact]
    public void NoExitNoNarrowingAfterIf()
    {
        Assert.NotEmpty(Errors("""
            class C { lobby: L | null = null;
                bad(): number { if (this.lobby !== null) { } return this.lobby.members; } }
            """));
    }

    [Fact]
    public void NarrowingDoesNotLeakOutOfItsBranch()
    {
        Assert.Single(Errors("""
            class C { lobby: L | null = null;
                bad(): number { if (this.lobby) { } else { return this.lobby.members; } return 0; } }
            """));
    }

    [Fact]
    public void StrictComparisonsRemoveOnlyTheirOwnNullishKind()
    {
        // `x !== undefined` does not exclude null, `x !== null` does not exclude undefined.
        Assert.Single(Errors("""
            function a(x: L | null): number { if (x !== undefined) { return x.members; } return 0; }
            """));
        Assert.Single(Errors("""
            function a(x: L | undefined): number { if (x !== null) { return x.members; } return 0; }
            """));
        Assert.Empty(Errors("""
            function a(x: L | undefined): number { if (x !== undefined) { return x.members; } return 0; }
            function b(x: L | null): number { if (x !== null) { return x.members; } return 0; }
            function c(x: L | null | undefined): number { if (x != null) { return x.members; } return 0; }
            function d(x: L | null | undefined): number { if (x !== null && x !== undefined) { return x.members; } return 0; }
            """));
    }

    [Fact]
    public void ShadowedRootDoesNotInheritOuterPathNarrowing()
    {
        // Keyed by symbol identity, not by name: the inner `o` is a different variable.
        Assert.Single(Errors("""
            function f(o: Holder, other: Holder): number {
                if (o.lobby !== null) {
                    {
                        const o = other;
                        return o.lobby.members;
                    }
                }
                return 0;
            }
            """));
        Assert.Empty(Errors("""
            function f(o: Holder): number {
                if (o.lobby !== null) {
                    {
                        const p = o;
                        return o.lobby.members;
                    }
                }
                return 0;
            }
            """));
    }

    [Fact]
    public void ThisNarrowingIsNotSharedWithANestedClassBody()
    {
        Assert.Single(Errors("""
            class C {
                lobby: L | null = null;
                m(): number {
                    if (this.lobby !== null) {
                        class Inner { lobby: L | null = null; read(): number { return this.lobby.members; } }
                        return new Inner().read();
                    }
                    return 0;
                }
            }
            """));
    }

    [Fact]
    public void TypeofNarrowsPrimitiveUnions()
    {
        Assert.Empty(Errors("""
            function a(x: number | string | null): number {
                if (typeof x === "string") { return x.length; }
                if (typeof x === "number") { return x + 1; }
                return 0;
            }
            function b(x: number | string): number {
                if (typeof x !== "string") { return x + 1; } else { return x.length; }
            }
            function c(x: number | string): number { if ("string" === typeof x) { return x.length; } return x + 1; }
            function d(x: number | string): number { if (typeof x == "number") { return x * 2; } return x.length; }
            function e(x: number | string): number { if (typeof x !== "number") return x.length; return x + 1; }
            """));
    }

    [Fact]
    public void TypeofOnPathsAndObjectKeepsNull()
    {
        Assert.Empty(Errors("""
            class V { v: number | string = 1; }
            function a(o: V): number { if (typeof o.v === "string") { return o.v.length; } else { return o.v + 1; } }
            """));
        // typeof null is "object": the null member survives an "object" test.
        Assert.Single(Errors("""
            function a(x: L | null): number { if (typeof x === "object") { return x.members; } return 0; }
            """));
        Assert.Empty(Errors("""
            function a(x: any): number { if (typeof x === "string") { return x.length; } return 0; }
            function b(x: L | string): number { if (typeof x === "object") { return x.members; } return x.length; }
            """));
    }

    [Fact]
    public void TypeofFunctionAndBooleanFilterUnionMembers()
    {
        Assert.Empty(Errors("""
            function a(x: (() => number) | number): number { if (typeof x === "function") { return x(); } return x; }
            function b(x: boolean | string): number { if (typeof x === "boolean") { return x ? 1 : 0; } return x.length; }
            """));
    }

    [Fact]
    public async Task TypeofNarrowingRunsCorrectly()
    {
        Assert.Equal("3,8,0", await Run("""
            function a(x: number | string | null): number {
                if (typeof x === "string") { return x.length; }
                if (typeof x === "number") { return x + 1; }
                return 0;
            }
            export function main(): string { return J([a("abc"), a(7), a(null)]); }
            """));
    }

    // The narrowing probe re-binds the member; it must bind silently.
    [Fact]
    public void NarrowingProbeDoesNotDuplicateDiagnostics()
    {
        foreach (var condition in new[]
        {
            "o.nope !== null", "o.nope", "!o.nope", "o.nope != null && true", "true && o.nope !== undefined",
            "typeof o.nope === \"string\"", "!(o.nope === null)"
        })
        {
            Assert.Single(Errors($"function f(o: Holder): number {{ if ({condition}) {{ return 1; }} return 0; }}"));
            Assert.Single(Errors($"function f(o: Holder): number {{ return {condition} ? 1 : 0; }}"));
            Assert.Single(Errors($"function f(o: Holder): number {{ while ({condition}) {{ return 1; }} return 0; }}"));
        }
    }

    [Fact]
    public void TypePredicateOnMemberPathBindsSilently()
    {
        Assert.Single(Errors("""
            function isL(x: any): x is L { return true; }
            function f(o: Holder): number { if (isL(o.nope)) { return 1; } return 0; }
            """));
    }
}
