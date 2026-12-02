using Xunit;

namespace TypeSharp.Tests;

// RT-11: `await` / `yield` around an optional chain. Work in the base (before the first `?.`) runs; work in
// anything after a short-circuit (arguments, index operands) must not; work after a passed guard runs once, in order.
// The chain stack check cannot see across a suspension, so these are executed, not only compiled.
public sealed class OptionalChainAsyncTests
{
    private const string Prelude = """
        class Lob {
            id: number = 7;
            members: number[] = [];
            get(k: number): number { return k + this.id; }
            me(): Lob { return this; }
        }
        let trace: string = "";
        async function bump(tag: string): Promise<number> { trace = trace + tag; return 0; }
        async function load(l: Lob | null, tag: string): Promise<Lob | null> { trace = trace + tag; return l; }
        function S(v: any): string { return v === undefined ? "u" : v === null ? "n" : "" + v; }
        function J(a: any[]): string { return a.map((v: any) => S(v)).join(","); }
        """;

    private static Task<string> Run(string source) => Rt08Harness.Run<string>(Prelude + "\n" + source);

    [Fact]
    public async Task AwaitInTheBaseRunsEvenWhenTheChainShortCircuits()
    {
        Assert.Equal("u,7,u,7|b1b2b3b4", await Run("""
            export async function main(): Promise<string> {
                const out: any[] = [];
                out.push((await load(null, "b1"))?.id);
                out.push((await load(new Lob(), "b2"))?.id);
                out.push((await load(null, "b3"))?.me().get(await bump("never")));
                out.push((await load(new Lob(), "b4"))?.me().id);
                return J(out) + "|" + trace;
            }
            """));
    }

    [Fact]
    public async Task AwaitInASkippedArgumentOrIndexIsNotRun()
    {
        Assert.Equal("u,u,u,|", await Run("""
            export async function main(): Promise<string> {
                const none: Lob | null = null;
                const out: any[] = [];
                out.push(none?.get(await bump("a")));
                out.push(none?.members[await bump("i")]);
                out.push(none?.me().get(await bump("c") + 1));
                return J(out) + ",|" + trace;
            }
            """));
    }

    [Fact]
    public async Task AwaitInsideTheChainAfterAPassedGuardRunsOnceInOrder()
    {
        Assert.Equal("7,9,8,xyz", await Run("""
            export async function main(): Promise<string> {
                const l: Lob | null = new Lob();
                l.members.push(8);
                l.members.push(9);
                const out: any[] = [];
                out.push(l?.get(await bump("x")));
                out.push(l?.members[await bump("y") + 1]);
                out.push(l?.me().members[await bump("z")]);
                return J(out) + "," + trace;
            }
            """));
    }

    [Fact]
    public async Task AwaitedChainResultTypesAndAwaitsAroundIt()
    {
        Assert.Equal("u,7", await Run("""
            async function viaPromise(l: Lob | null): Promise<number | undefined> { return l?.id; }
            export async function main(): Promise<string> {
                const a = await viaPromise(null);
                const b = await viaPromise(new Lob());
                return J([a, b]);
            }
            """));
    }

    [Fact]
    public async Task ChainsInsideLoopsWithAwait()
    {
        Assert.Equal("7,8,9,u|ab", await Run("""
            export async function main(): Promise<string> {
                const out: any[] = [];
                const list: (Lob | null)[] = [];
                const first = new Lob();
                list.push(first);
                list.push(first);
                list.push(first);
                list.push(null);
                let i = 0;
                for (const l of list) {
                    out.push(l?.get(i + await bump(i == 0 ? "a" : i == 1 ? "b" : "")));
                    i = i + 1;
                }
                return J(out) + "|" + trace;
            }
            """));
    }

    // `yield` is a statement here (it has no value to receive), so it cannot sit inside a chain; the generator
    // cases are chains between suspensions, in the plain state machine and inside try/finally regions.
    [Fact]
    public async Task ChainsBetweenYieldsInAGenerator()
    {
        Assert.Equal("u,u,u|0|7,u,7,u|2", await Run("""
            let ticks = 0;
            function tick(): number { ticks = ticks + 1; return 0; }
            function* walk(l: Lob | null): any {
                yield l?.get(tick());
                yield l?.me().members[tick()];
                yield l?.me().id;
            }
            export function main(): string {
                const a: any = walk(null);
                const b: any = walk(new Lob());
                const none: any[] = [a.next().value, a.next().value, a.next().value];
                const afterNone = ticks;
                const some: any[] = [b.next().value, b.next().value, b.next().value, b.next().value];
                return J(none) + "|" + afterNone + "|" + J(some) + "|" + ticks;
            }
            """));
    }

    [Fact]
    public async Task ChainsInsideTryFinallyRegionsOfAGenerator()
    {
        Assert.Equal("u,u,99,u|7,0,99", await Run("""
            function* guarded(l: Lob | null): any {
                try {
                    yield l?.get(0);
                    yield l?.me().members.length;
                } finally {
                    yield 99;
                }
            }
            export function main(): string {
                const none: any = guarded(null);
                const some: any = guarded(new Lob());
                const a: any[] = [none.next().value, none.next().value, none.next().value, none.next().value];
                const b: any[] = [some.next().value, some.next().value, some.next().value];
                return J(a) + "|" + J(b);
            }
            """));
    }
}
