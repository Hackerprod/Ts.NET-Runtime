using Xunit;

namespace TypeSharp.Tests;

// RT-10c: narrowings are stored on top of the declared type, so writes inside a
// narrowing are checked against the declared type and kill the narrowing; loops
// and function bodies cannot see a narrowing that a later write undoes.
public sealed class NarrowingInvalidationTests
{
    private const string Prelude = """
        class L { members: number = 3; next: L | null = null; }
        class Holder { lobby: L | null = null; other: L | null = null; }
        function J(a: any[]): string { return a.join(","); }

        """;

    private static Task<string> Run(string source) => Rt08Harness.Run<string>(Prelude + source);

    private static List<string> Errors(string source) => Rt08Harness.Errors(Prelude + source);

    // The read of the stale narrowing is rejected: the member comes back nullable.
    private static void AssertMemberError(List<string> errors) =>
        Assert.True(errors.Count > 0 && errors.All(e => e.Contains("'number?'") || e.Contains("number | null") ||
            e.Contains("'members'") || e.Contains("'void'") || e.Contains("L | null")), string.Join("; ", errors));

    // ---- declared type -----------------------------------------------------

    [Fact]
    public async Task AssignNullToNarrowedLocalAllowed()
    {
        Assert.Equal("1", await Run("""
            export function main(): string {
                let x: L | null = new L();
                if (x !== null) { x = null; }
                return x === null ? "1" : "0";
            }
            """));
    }

    [Fact]
    public async Task AssignNullToNarrowedFieldInsideGuard()
    {
        Assert.Equal("3,true", await Run("""
            class C {
                lobby: L | null = new L();
                drop(): number {
                    if (this.lobby !== null) { const n = this.lobby.members; this.lobby = null; return n; }
                    return -1;
                }
            }
            export function main(): string {
                const c = new C();
                return J([c.drop(), c.lobby === null]);
            }
            """));
    }

    [Fact]
    public async Task WhileThisFieldWithAssignmentInBody()
    {
        Assert.Equal("3,0", await Run("""
            class C {
                lobby: L | null = null;
                f(): number { let s = 0; while (this.lobby) { s += this.lobby.members; this.lobby = null; } return s; }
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
    public async Task WhileNextPointerWalk()
    {
        Assert.Equal("9", await Run("""
            export function main(): string {
                const a = new L();
                const b = new L();
                const c = new L();
                a.next = b;
                b.next = c;
                let n: L | null = a;
                let s = 0;
                while (n !== null) { s += n.members; n = n.next; }
                return "" + s;
            }
            """));
    }

    [Fact]
    public async Task ReassignedParameterInsideGuardKeepsDeclaredType()
    {
        Assert.Equal("0,3", await Run("""
            function f(l: L | null): number {
                if (l !== null) { l = null; }
                return l === null ? 0 : l.members;
            }
            export function main(): string { return J([f(new L()), f(null) + 3]); }
            """));
    }

    // ---- invalidation ------------------------------------------------------

    [Fact]
    public void StaleNarrowingAfterAssignmentIsError()
    {
        AssertMemberError(Errors("""
            function f(x: L | null): number {
                if (x !== null) { x = null; return x.members; }
                return 0;
            }
            """));
        AssertMemberError(Errors("""
            class C {
                lobby: L | null = null;
                m(): number {
                    if (this.lobby !== null) { this.lobby = null; return this.lobby.members; }
                    return 0;
                }
            }
            """));
    }

    [Fact]
    public void AssignmentKillsPathAndDescendants()
    {
        AssertMemberError(Errors("""
            class D { c: Holder = new Holder(); }
            function f(d: D, other: Holder): number {
                if (d.c.lobby !== null) { d.c = other; return d.c.lobby.members; }
                return 0;
            }
            """));
        // A write to a sibling keeps the narrowing.
        Assert.Empty(Errors("""
            class D { c: Holder = new Holder(); }
            function f(d: D): number {
                if (d.c.lobby !== null) { d.c.other = null; return d.c.lobby.members; }
                return 0;
            }
            """));
    }

    [Fact]
    public void RootWriteKillsEveryPathBelowIt()
    {
        AssertMemberError(Errors("""
            function f(h: Holder, other: Holder): number {
                if (h.lobby !== null) { h = other; return h.lobby.members; }
                return 0;
            }
            """));
    }

    [Fact]
    public void DeleteAndDestructuringKill()
    {
        AssertMemberError(Errors("""
            class C {
                lobby: L | null = null;
                m(): number { if (this.lobby !== null) { delete this.lobby; return this.lobby.members; } return 0; }
            }
            """));
        AssertMemberError(Errors("""
            function f(x: L | null, xs: (L | null)[]): number {
                if (x !== null) { [x] = xs; return x.members; }
                return 0;
            }
            """));
    }

    [Fact]
    public void IncrementAndArithmeticCompoundKeepNarrowing()
    {
        Assert.Empty(Errors("""
            function f(n: number | null): number {
                if (n !== null) { n++; n += 2; return n + 1; }
                return 0;
            }
            """));
    }

    [Fact]
    public void ConditionThatWritesWhatItTestsProvesNothing()
    {
        AssertMemberError(Errors("""
            function f(x: L | null, y: L | null): number {
                if (x !== null && (x = y) === null) { return x.members; }
                return 0;
            }
            """));
    }

    [Fact]
    public void CallDoesNotInvalidatePath()
    {
        // Same as TypeScript: calls do not reset member narrowings.
        Assert.Empty(Errors("""
            class C {
                lobby: L | null = null;
                reset(): void { this.lobby = null; }
                m(): number { if (this.lobby !== null) { this.reset(); return this.lobby.members; } return 0; }
            }
            """));
    }

    [Fact]
    public void AliasAssignmentDoesNotInvalidate()
    {
        // Documented gap (also TypeScript's): writes through an alias are not tracked.
        Assert.Empty(Errors("""
            class C {
                lobby: L | null = null;
                m(): number { const t = this; if (this.lobby !== null) { t.lobby = null; return this.lobby.members; } return 0; }
            }
            """));
    }

    // ---- loops (the three unsound prototype cases) ---------------------------------

    [Fact]
    public void LoopBackEdgeKillsNarrowingOfVariableWrittenInBody()
    {
        AssertMemberError(Errors("""
            function f(x: L | null, c: boolean): number {
                let n = 0;
                if (x !== null) { while (c) { n = n + x.members; x = null; } }
                return n;
            }
            """));
        AssertMemberError(Errors("""
            function f(x: L | null, c: boolean): number {
                let n = 0;
                if (x !== null) { do { n = n + x.members; x = null; } while (c); }
                return n;
            }
            """));
        AssertMemberError(Errors("""
            function f(x: L | null): number {
                let n = 0;
                if (x !== null) { for (let i = 0; i < 3; i++) { n = n + x.members; x = null; } }
                return n;
            }
            """));
        AssertMemberError(Errors("""
            function f(x: L | null, xs: number[]): number {
                let n = 0;
                if (x !== null) { for (const v of xs) { n = n + x.members + v; x = null; } }
                return n;
            }
            """));
    }

    [Fact]
    public void LoopBackEdgeKillsMemberPathWrittenInBodyOrIncrementor()
    {
        AssertMemberError(Errors("""
            class C {
                lobby: L | null = null;
                m(c: boolean): number {
                    let n = 0;
                    if (this.lobby !== null) { while (c) { n = n + this.lobby.members; this.lobby = null; } }
                    return n;
                }
            }
            """));
        AssertMemberError(Errors("""
            class C {
                lobby: L | null = null;
                m(): number {
                    let n = 0;
                    if (this.lobby !== null) { for (let i = 0; i < 3; this.lobby = null) { n = n + this.lobby.members; i++; } }
                    return n;
                }
            }
            """));
    }

    [Fact]
    public void LoopWithoutWritesKeepsNarrowing()
    {
        Assert.Empty(Errors("""
            function f(x: L | null, c: boolean): number {
                let n = 0;
                if (x !== null) { while (c) { n = n + x.members; if (n > 5) break; } }
                return n;
            }
            """));
    }

    [Fact]
    public void LoopKillOutlivesTheLoop()
    {
        AssertMemberError(Errors("""
            function f(x: L | null, c: boolean): number {
                if (x === null) return 0;
                while (c) { x = null; c = false; }
                return x.members;
            }
            """));
    }

    // ---- function barrier -------------------------------------------------------

    [Fact]
    public void LambdaDropsThisPathNarrowing()
    {
        AssertMemberError(Errors("""
            class C {
                lobby: L | null = null;
                m(): number {
                    if (this.lobby !== null) {
                        const g = (): number => this.lobby.members;
                        this.lobby = null;
                        return g();
                    }
                    return 0;
                }
            }
            """));
        AssertMemberError(Errors("""
            function f(h: Holder): number {
                if (h.lobby !== null) { const g = (): number => h.lobby.members; return g(); }
                return 0;
            }
            """));
    }

    [Fact]
    public void LambdaDropsNarrowingOfReassignedVariables()
    {
        AssertMemberError(Errors("""
            function f(x: L | null): number {
                let y = x;
                if (y !== null) { const g = (): number => y.members; y = null; return g(); }
                return 0;
            }
            """));
        AssertMemberError(Errors("""
            function f(x: L | null): number {
                if (x !== null) { const g = (): number => x.members; x = null; return g(); }
                return 0;
            }
            """));
    }

    [Fact]
    public async Task LambdaKeepsNarrowingOfConstAndNeverReassigned()
    {
        Assert.Equal("3,3,3,0", await Run("""
            function viaParam(x: L | null): number {
                if (x === null) return 0;
                const g = (): number => x.members;
                return g();
            }
            function viaConst(h: Holder): number {
                const l = h.lobby;
                if (l === null) return 0;
                return [1].map((i): number => l.members)[0];
            }
            function viaLet(h: Holder): number {
                let l = h.lobby;
                if (!l) return 0;
                return [1].map((i): number => l.members)[0];
            }
            export function main(): string {
                const h = new Holder();
                const none = viaParam(null);
                h.lobby = new L();
                return J([viaParam(new L()), viaConst(h), viaLet(h), none]);
            }
            """));
    }

    [Fact]
    public void LambdaOwnNarrowingStillWorksInsideTheBody()
    {
        Assert.Empty(Errors("""
            class C {
                lobby: L | null = null;
                m(): number {
                    const g = (): number => { if (!this.lobby) return 0; return this.lobby.members; };
                    return g();
                }
            }
            function f(x: L | null): number {
                const g = (): number => { if (x !== null) { return x.members; } return 0; };
                x = null;
                return g();
            }
            """));
    }

    [Fact]
    public void AssignmentInsideALambdaKillsTheNarrowingAtTheDefinitionSite()
    {
        // Conservative on purpose (TypeScript would keep it): do not "fix" without
        // proving the lambda cannot run before the next read.
        AssertMemberError(Errors("""
            function f(x: L | null): number {
                if (x !== null) { const clear = () => { x = null; }; return x.members; }
                return 0;
            }
            """));
    }

    [Fact]
    public void ShadowedLocalNotAffectedByOuterWrite()
    {
        Assert.Empty(Errors("""
            function f(x: L | null): number {
                if (x !== null) {
                    { let x = 0; x = 5; }
                    return x.members;
                }
                return 0;
            }
            """));
    }

    [Fact]
    public void WriteInTheNonExitingBranchKillsTheEarlyExitGuard()
    {
        AssertMemberError(Errors("""
            function f(x: L | null): number {
                if (x === null) { return 0; } else { x = null; }
                return x.members;
            }
            """));
        AssertMemberError(Errors("""
            class C {
                l: L | null = null;
                f(): number {
                    if (this.l !== null) { this.l = null; } else { return 0; }
                    return this.l.members;
                }
            }
            """));
        Assert.Empty(Errors("""
            class C {
                l: L | null = null;
                f(): number {
                    if (this.l === null) { this.l = new L(); return 0; }
                    return this.l.members;
                }
            }
            """));
    }
}
