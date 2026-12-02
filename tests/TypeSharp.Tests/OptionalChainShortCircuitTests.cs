using Xunit;

namespace TypeSharp.Tests;

// RT-11: an optional chain short-circuits as a whole to `undefined`: nothing after the first nullish `?.`
// is evaluated (members, index operands, call arguments). A real `null` read through a chain stays `null`.
public sealed class OptionalChainShortCircuitTests
{
    private const string Prelude = """
        class Inner { v: number = 5; z: number | null = null; self(): Inner { return this; } n: Inner | null = null; }
        class Lob {
            id: number = 7;
            inner: Inner | null = null;
            real: Inner = new Inner();
            members: number[] = [];
            s: string = "ab";
            fn: (() => number) | null = null;
            m(): number { return this.id; }
            get(k: number): number { return k + this.id; }
            me(): Lob { return this; }
        }
        let calls: number = 0;
        function tick(): number { calls = calls + 1; return 0; }
        function S(v: any): string { return v === undefined ? "u" : v === null ? "n" : "" + v; }
        function J(a: any[]): string { return a.map((v: any) => S(v)).join(","); }
        """;

    private static Task<string> Run(string source) => Rt08Harness.Run<string>(Prelude + "\n" + source);

    [Fact]
    public async Task ShortCircuitSkipsMemberIndexAndCallArguments()
    {
        Assert.Equal("u,u,u,u,u,u,u,0", await Run("""
            export function main(): string {
                const l: Lob | null = null;
                const out: any[] = [];
                out.push(l?.members.map((x: number) => x + 1));
                out.push(l?.members[tick()]);
                out.push(l?.get(tick()));
                out.push(l?.real.self().self().v);
                out.push(l?.me().me().id);
                out.push(l?.s.length);
                out.push(l?.members.length);
                out.push(calls);
                return J(out);
            }
            """));
    }

    [Fact]
    public async Task NonShortCircuitedChainsKeepTheirValues()
    {
        Assert.Equal("5,5,7,9,2,2,3,4,2", await Run("""
            export function main(): string {
                const l: Lob | null = new Lob();
                l.members.push(1);
                l.members.push(2);
                const out: any[] = [];
                out.push(l?.real.v);
                out.push(l?.real.self().v);
                out.push(l?.me().m());
                out.push(l?.get(2));
                out.push(l?.members.length);
                out.push(l?.s.length);
                const mapped = l?.members.map((x: number) => x + 2);
                out.push(mapped?.[0]);
                out.push(mapped?.[1]);
                out.push(l?.members[tick() + 1]);
                return J(out);
            }
            """));
    }

    [Fact]
    public async Task RealNullFieldStaysNullButAShortCircuitIsUndefined()
    {
        Assert.Equal("n,n,u,u,n", await Run("""
            export function main(): string {
                const l: Lob | null = new Lob();
                const none: Lob | null = null;
                const out: any[] = [];
                out.push(l?.inner);
                out.push(l?.real.z);
                out.push(l?.inner?.v);
                out.push(none?.real.z);
                out.push(l?.real.self().z);
                return J(out);
            }
            """));
    }

    [Fact]
    public async Task NonNullAssertionStaysInTheChain()
    {
        Assert.Equal("u,u,5,0", await Run("""
            export function main(): string {
                const none: Lob | null = null;
                const l: Lob | null = new Lob();
                const out: any[] = [];
                out.push(none?.inner!.v);
                out.push(none?.real!);
                out.push(l?.real!.v);
                out.push(calls);
                return J(out);
            }
            """));
    }

    [Fact]
    public async Task OptionalCallLinksShortCircuitTheChain()
    {
        Assert.Equal("u,7,u,u,0", await Run("""
            function viaCallee(f: (() => Lob) | null): any { return f?.()["id"]; }
            export function main(): string {
                const l: Lob | null = new Lob();
                const none: Lob | null = null;
                const out: any[] = [];
                out.push(viaCallee(null));
                out.push(viaCallee(() => new Lob()));
                out.push(l?.fn?.());
                out.push(none?.fn?.());
                out.push(calls);
                return J(out);
            }
            """));
    }

    [Fact]
    public async Task OptionalCallDoesNotEvaluateArgumentsWhenCalleeIsNullish()
    {
        Assert.Equal("u,1", await Run("""
            function noFn(): ((x: number) => number) | null { return null; }
            export function main(): string {
                const f = noFn();
                const g: ((x: number) => number) | null = (x: number) => x + 1;
                const out: any[] = [];
                out.push(f?.(tick()));
                out.push(g?.(tick()));
                return J(out);
            }
            """));
    }

    [Fact]
    public async Task OptionalIndexCallLinks()
    {
        Assert.Equal("u,u,u,3,0", await Run("""
            export function main(): string {
                const none: any = null;
                const o: any = { f: (x: number) => x + 2, arr: [1, 2] };
                const out: any[] = [];
                out.push(none?.["f"](tick()));
                out.push(none?.["arr"][tick()].toFixed());
                out.push(o?.["missing"]?.(tick()));
                out.push(o?.["f"](1));
                out.push(calls);
                return J(out);
            }
            """));
    }

    [Fact]
    public async Task ParenthesisedChainEndsTheChainAndThrowsOnUndefined()
    {
        Assert.Equal("TypeError,TypeError,TypeError,5,u,7", await Run("""
            function name(f: () => any): string {
                try { f(); return "none"; } catch (e) { return (e as any).name; }
            }
            export function main(): string {
                const none: Lob | null = null;
                const l: Lob | null = new Lob();
                const out: any[] = [];
                out.push(name(() => (none?.inner).v));
                out.push(name(() => (none?.members)[0]));
                out.push(name(() => (none?.m)()));
                out.push((l?.real).v);
                out.push((l?.inner)?.v);
                out.push((l?.m)());
                return J(out);
            }
            """));
    }

    [Fact]
    public async Task DeleteOptionalChain()
    {
        Assert.Equal("true,true,true,false,0", await Run("""
            export function main(): string {
                const none: any = null;
                const o: any = { a: { b: 1 } };
                const out: any[] = [];
                out.push(delete none?.a);
                out.push(delete none?.a.b.c);
                out.push(delete none?.[tick()]);
                out.push(delete o?.a.b && "b" in o.a);
                out.push(calls);
                return J(out);
            }
            """));
        Assert.Equal("true,false,{}", await Run("""
            export function main(): string {
                const o: any = { a: { b: 1 } };
                const out: any[] = [];
                out.push(delete o?.a.b);
                out.push("b" in o.a);
                out.push(JSON.stringify(o.a));
                return J(out);
            }
            """));
    }

    [Fact]
    public async Task ChainsInsideArgumentsAndIndexesAreIndependent()
    {
        Assert.Equal("u,u,7,u,8", await Run("""
            export function main(): string {
                const l: Lob | null = new Lob();
                const none: Lob | null = null;
                const out: any[] = [];
                out.push(none?.get(l?.id ?? 0));
                out.push(none?.members[l?.id ?? 0]);
                out.push(l?.get(none?.id ?? 0));
                out.push(none?.get(none?.id ?? 0));
                out.push(l?.get(l?.id ? 1 : 0));
                return J(out);
            }
            """));
    }

    [Fact]
    public async Task AnyObjectMissingPropertyThroughChainEqualsPlainRead()
    {
        Assert.Equal("true,true,true,false,n,u", await Run("""
            export function main(): string {
                const o: any = { n: null, inner: { k: 1 } };
                const none: any = null;
                const out: any[] = [];
                out.push(o.zz === undefined);
                out.push(o?.zz === undefined);
                out.push(o?.inner.zz === undefined);
                out.push(o?.n === undefined);
                out.push(o?.n);
                out.push(none?.n.zz);
                return J(out);
            }
            """));
    }

    [Fact]
    public async Task TypeofAndComparisonsSeeUndefined()
    {
        Assert.Equal("undefined,true,true,false,number", await Run("""
            export function main(): string {
                const none: Lob | null = null;
                const l: Lob | null = new Lob();
                const out: any[] = [];
                out.push(typeof none?.real.v);
                out.push(none?.real.v === undefined);
                out.push(none?.real.v == null);
                out.push(none?.real.v === null);
                out.push(typeof l?.real.v);
                return out.join(",");
            }
            """));
    }

    [Fact]
    public async Task ChainResultFeedsNullishCoalescingAndConditions()
    {
        Assert.Equal("0,7,no,yes", await Run("""
            export function main(): string {
                const none: Lob | null = null;
                const l: Lob | null = new Lob();
                const out: any[] = [none?.real.v ?? 0, l?.me().id ?? 0, none?.real.v ? "yes" : "no", l?.me().id ? "yes" : "no"];
                return out.join(",");
            }
            """));
    }

    // Specialised receivers (string, Map, Set, Date, bigint): a nullish receiver skips the call and its
    // arguments; a present receiver evaluates arguments exactly once.
    [Theory]
    [InlineData("string | null", "\"abc\"", "x?.toUpperCase()", "ABC")]
    [InlineData("string | null", "\"abc\"", "x?.indexOf(\"b\", tick())", "1")]
    [InlineData("string | null", "\"abc\"", "x?.slice(tick(), 2)", "ab")]
    [InlineData("Map<string, number> | null", "new Map<string, number>()", "x?.get(\"k\" + tick())", "u")]
    [InlineData("Map<string, number> | null", "new Map<string, number>()", "x?.has(\"k\" + tick())", "false")]
    [InlineData("Set<number> | null", "new Set<number>()", "x?.has(tick())", "false")]
    [InlineData("Set<number> | null", "new Set<number>()", "x?.add(tick()).size", "1")]
    [InlineData("Date | null", "new Date(5)", "x?.setTime(tick())", "0")]
    [InlineData("any", "\"abc\"", "x?.toUpperCase()", "ABC")]
    [InlineData("any", "new Map<string, number>()", "x?.get(\"k\" + tick())", "u")]
    public async Task SpecialisedReceiverPresentEvaluatesArgumentsOnce(string type, string init, string expression, string expected)
    {
        var present = await Run($$"""
            export function main(): string {
                const x: {{type}} = {{init}};
                const r: any = {{expression}};
                return S(r) + "/" + calls;
            }
            """);
        Assert.Equal(expected + "/" + (expression.Contains("tick()") ? 1 : 0), present);
    }

    [Theory]
    [InlineData("string | null", "x?.toUpperCase()")]
    [InlineData("string | null", "x?.indexOf(\"b\", tick())")]
    [InlineData("string | null", "x?.slice(tick(), 2).length")]
    [InlineData("string | null", "x?.length")]
    [InlineData("Map<string, number> | null", "x?.get(\"k\" + tick())")]
    [InlineData("Map<string, number> | null", "x?.has(\"k\" + tick())")]
    [InlineData("Map<string, number> | null", "x?.size")]
    [InlineData("Set<number> | null", "x?.has(tick())")]
    [InlineData("Set<number> | null", "x?.add(tick()).size")]
    [InlineData("Date | null", "x?.getTime()")]
    [InlineData("Date | null", "x?.setTime(tick())")]
    [InlineData("Date | null", "x?.toISOString().length")]
    [InlineData("any", "x?.toString()")]
    [InlineData("any", "x?.toString().length")]
    [InlineData("any", "x?.toUpperCase(tick())")]
    [InlineData("any", "x?.get(tick()).foo")]
    [InlineData("any", "x?.getTime(tick())")]
    public async Task SpecialisedReceiverNullSkipsCallAndArguments(string type, string expression)
    {
        Assert.Equal("u/0", await Run($$"""
            export function main(): string {
                const x: {{type}} = null;
                const r: any = {{expression}};
                return S(r) + "/" + calls;
            }
            """));
    }

    [Fact]
    public async Task OptionalChainOnDateWithNullReceiverDoesNotThrow()
    {
        Assert.Equal("u,u,5", await Run("""
            class Holder { when: Date | null = null; }
            export function main(): string {
                const h: Holder = new Holder();
                const d: Date | null = null;
                const out: any[] = [];
                out.push(d?.getTime());
                out.push(h.when?.getTime());
                h.when = new Date(5);
                out.push(h.when?.getTime());
                return J(out);
            }
            """));
    }

    [Fact]
    public async Task ChainsAsStatementsInLoopsAndNestedFunctions()
    {
        Assert.Equal("u,u,9", await Run("""
            export function main(): string {
                const none: Lob | null = null;
                const l: Lob | null = new Lob();
                let sum = 0;
                for (let i = 0; i < 3; i++) { none?.get(tick()); sum += l?.get(i) ?? 0; }
                const f = (x: Lob | null) => x?.real.self().v;
                none?.get(tick());
                return J([f(none), none?.members.map((x: number) => x * tick()), sum - 15 + calls]);
            }
            """));
    }
}
