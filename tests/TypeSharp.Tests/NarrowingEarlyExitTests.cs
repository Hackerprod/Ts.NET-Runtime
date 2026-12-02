using Xunit;

namespace TypeSharp.Tests;

// RT-10b: early-exit guards narrow `this.x` / `a.b.c` paths until the end of the
// enclosing block, like they already did for locals and parameters.
public sealed class NarrowingEarlyExitTests
{
    private const string Prelude = """
        class L { members: number = 3; }
        class Holder { lobby: L | null = null; other: L | null = null; }
        function J(a: any[]): string { return a.join(","); }

        """;

    private static Task<string> Run(string source) => Rt08Harness.Run<string>(Prelude + source);

    private static List<string> Errors(string source) => Rt08Harness.Errors(Prelude + source);

    [Fact]
    public async Task GuardReturnNarrowsThisField()
    {
        Assert.Equal("-2,-3,3,3", await Run("""
            class C {
                lobby: L | null = null;
                b(): number { if (!this.lobby) return -2; return this.lobby.members; }
                c(): number { if (this.lobby === null) { return -3; } return this.lobby.members; }
            }
            export function main(): string {
                const c = new C();
                const none = [c.b(), c.c()];
                c.lobby = new L();
                return J([none[0], none[1], c.b(), c.c()]);
            }
            """));
    }

    [Fact]
    public async Task GuardThrowNarrowsThisField()
    {
        Assert.Equal("3,boom", await Run("""
            class C {
                lobby: L | null = null;
                m(): number { if (!this.lobby) throw new Error("boom"); return this.lobby.members; }
            }
            export function main(): string {
                const c = new C();
                let msg = "";
                try { c.m(); } catch (e) { msg = "boom"; }
                c.lobby = new L();
                return J([c.m(), msg]);
            }
            """));
    }

    [Fact]
    public async Task GuardContinueAndBreakInLoops()
    {
        Assert.Equal("6,3", await Run("""
            class C {
                items: (L | null)[] = [];
                cur: L | null = null;
                sum(): number {
                    let s = 0;
                    for (let i = 0; i < this.items.length; i++) {
                        this.cur = this.items[i];
                        if (!this.cur) continue;
                        s += this.cur.members;
                    }
                    return s;
                }
                first(): number {
                    let s = 0;
                    for (let i = 0; i < this.items.length; i++) {
                        this.cur = this.items[i];
                        if (!this.cur) break;
                        s += this.cur.members;
                    }
                    return s;
                }
            }
            export function main(): string {
                const c = new C();
                c.items.push(new L());
                c.items.push(null);
                c.items.push(new L());
                return J([c.sum(), c.first()]);
            }
            """));
    }

    [Fact]
    public async Task ElseBranchThatExitsNarrowsWithTheTruePath()
    {
        Assert.Equal("3,-1", await Run("""
            class C {
                lobby: L | null = null;
                m(): number {
                    if (this.lobby) { } else { return -1; }
                    return this.lobby.members;
                }
            }
            export function main(): string {
                const c = new C();
                const none = c.m();
                c.lobby = new L();
                return J([c.m(), none]);
            }
            """));
    }

    [Fact]
    public async Task OrConditionGuardNarrowsBothOperands()
    {
        Assert.Equal("6,-1", await Run("""
            class C {
                a: L | null = null;
                b: L | null = null;
                m(): number {
                    if (!this.a || !this.b) return -1;
                    return this.a.members + this.b.members;
                }
            }
            export function main(): string {
                const c = new C();
                const none = c.m();
                c.a = new L();
                c.b = new L();
                return J([c.m(), none]);
            }
            """));
    }

    [Fact]
    public void PathGuardOnAMemberChain()
    {
        Assert.Empty(Errors("""
            function f(h: Holder): number {
                if (h.lobby === null) return 0;
                return h.lobby.members;
            }
            """));
    }

    [Fact]
    public void TypeofEarlyExitNarrows()
    {
        Assert.Empty(Errors("""
            function f(x: number | string): number {
                if (typeof x !== "number") return x.length;
                return x + 1;
            }
            class V { v: number | string = 1; }
            function g(o: V): number {
                if (typeof o.v === "string") return o.v.length;
                return o.v + 1;
            }
            """));
    }

    [Fact]
    public void GuardDoesNotLeakOutOfItsBlock()
    {
        Assert.Single(Errors("""
            class C {
                lobby: L | null = null;
                m(flag: boolean): number {
                    if (flag) {
                        if (!this.lobby) return 0;
                        this.lobby.members;
                    }
                    return this.lobby.members;
                }
            }
            """));
    }

    [Fact]
    public void GuardWithoutExitDoesNotNarrow()
    {
        Assert.Single(Errors("""
            class C {
                lobby: L | null = null;
                m(): number {
                    if (!this.lobby) { this.lobby = new L(); }
                    return this.lobby.members;
                }
            }
            """));
    }

    [Fact]
    public void GuardBothBranchesExitIsAccepted()
    {
        Assert.Empty(Errors("""
            class C {
                lobby: L | null = null;
                m(): number {
                    if (this.lobby) { return 1; } else { return 2; }
                }
            }
            """));
    }

    [Fact]
    public void GuardInsideBracedSwitchCaseNarrows()
    {
        Assert.Empty(Errors("""
            class C {
                lobby: L | null = null;
                m(k: number): number {
                    switch (k) {
                        case 1: {
                            if (!this.lobby) return 0;
                            return this.lobby.members;
                        }
                        default: return -1;
                    }
                }
            }
            """));
    }

    [Fact]
    public void GuardInsideArrowBlockDoesNotLeakToOuter()
    {
        Assert.Single(Errors("""
            class C {
                lobby: L | null = null;
                m(): number {
                    const f = (): number => {
                        if (!this.lobby) return 0;
                        return 1;
                    };
                    f();
                    return this.lobby.members;
                }
            }
            """));
    }

    [Fact]
    public async Task SkynetLobbyShapeCompilesAndRuns()
    {
        Assert.Equal("2,-1,2,0", await Run("""
            class Member { id: number = 0; constructor(id: number) { this.id = id; } }
            class Lobby {
                members: Member[] | null = null;
                find(id: number): Member | null {
                    if (this.members === null) return null;
                    return this.members.find(m => m.id === id) ?? null;
                }
            }
            class Gc {
                lobby: Lobby | null = null;
                members: Member[] = [];
                join(m: Member): void {
                    if (!this.lobby) return;
                    if (this.lobby.members === null) return;
                    this.lobby.members.push(m);
                }
                size(): number {
                    const l = this.lobby;
                    if (l && l.members) return l.members.length;
                    return 0;
                }
            }
            export function main(): string {
                const gc = new Gc();
                const none = new Lobby().find(1);
                gc.join(new Member(9));
                const lobby = new Lobby();
                lobby.members = [];
                gc.lobby = lobby;
                gc.join(new Member(1));
                gc.join(new Member(2));
                const found = lobby.find(2);
                return J([gc.size(), none === null ? -1 : 0, found === null ? -1 : found.id, new Gc().size()]);
            }
            """));
    }
}
