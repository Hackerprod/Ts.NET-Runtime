using Xunit;

namespace TypeSharp.Tests;

// RT-37 phase 1: Record<K, V> beyond the exact Record<string, number> (TsStringNumberRecordType stays as is).
public sealed class RecordTypeTests
{
    private const string Http = """
        interface Request { path: string }
        interface Response { body: string }
        function handleA(req: Request): Response { return { body: "A" + req.path }; }
        """;

    // Acceptance gate: the route table of a request router.
    [Fact]
    public async Task RouteTableRunsEndToEnd()
    {
        Assert.Equal("Ax|y|z!|Aq|4", await Rt08Harness.Run<string>(Http + """

            const routes: Record<string, (req: Request) => Response | Promise<Response>> = {
                a: handleA,
                b: async (r) => ({ body: r.path }),
                c(r) { return { body: r.path + "!" }; }
            };
            async function dispatch(name: string, req: Request): Promise<Response> {
                const res = await routes[name](req);
                return res;
            }
            export async function main(): Promise<string> {
                const a = await dispatch("a", { path: "x" });
                const b = await dispatch("b", { path: "y" });
                const c = await dispatch("c", { path: "z" });
                const k = "d";
                routes[k] = handleA;
                const d = await routes[k]({ path: "q" });
                return a.body + "|" + b.body + "|" + c.body + "|" + d.body + "|" + Object.keys(routes).length;
            }
            """));
    }

    [Fact]
    public async Task RouteTableWithClassesAndNoErrors()
    {
        const string source = """
            class Request { path: string = ""; constructor(p: string) { this.path = p; } }
            class Response { constructor(public body: string) { } }
            function handleA(req: Request): Response { return new Response("A" + req.path); }
            const routes: Record<string, (req: Request) => Response | Promise<Response>> = {
                a: handleA,
                b: async (r) => new Response(r.path),
                c(r) { return new Response(r.path + "!"); }
            };
            export async function main(): Promise<string> {
                const r1 = await routes["a"](new Request("1"));
                const r2 = await routes["b"](new Request("2"));
                const r3 = await routes.c(new Request("3"));
                return r1.body + r2.body + r3.body;
            }
            """;
        Assert.Empty(Rt08Harness.Errors(source));
        Assert.Equal("A123!", await Rt08Harness.Run<string>(source));
    }

    [Fact]
    public async Task DynamicKeysReadWriteAndEnumerate()
    {
        Assert.Equal("Az,3,3,true", await Rt08Harness.Run<string>(Http + """

            export function main(): string {
                const routes: Record<string, (req: Request) => Response> = { a: handleA, b: (r) => ({ body: r.path }) };
                const k = "c";
                routes[k] = handleA;
                routes.d = handleA;
                delete routes["d"];
                let count = 0;
                for (const key in routes) { count++; }
                return routes[k]({ path: "z" }).body + "," + Object.keys(routes).length + "," + count + "," + (routes["zz"] === undefined || routes["zz"] == null);
            }
            """));
    }

    [Fact]
    public async Task NonPrimitiveValues()
    {
        Assert.Equal("p,true,3,x,2", await Rt08Harness.Run<string>("""
            export function main(): string {
                const a: Record<string, string[]> = { x: ["p"] };
                const b: Record<string, boolean> = { t: true };
                const c: Record<string, { n: number }> = { q: { n: 3 } };
                const d: Record<number, string> = { 3: "x" };
                const e: Record<string, Array<number>> = { k: [1, 2] };
                return a["x"][0] + "," + b["t"] + "," + c["q"].n + "," + d[3] + "," + e["k"].length;
            }
            """));
    }

    [Fact]
    public async Task LiteralUnionKeysExpandToProperties()
    {
        Assert.Equal("3", await Rt08Harness.Run<string>("""
            export function main(): string {
                const m: Record<"a" | "b", number> = { a: 1, b: 2 };
                return "" + (m.a + m.b);
            }
            """));
        var errors = Rt08Harness.Errors("""
            const m: Record<"a" | "b", number> = { a: 1 };
            """);
        Assert.Contains(errors, e => e.Contains("Property 'b' is missing in object literal"));
        errors = Rt08Harness.Errors("""
            const m: Record<"a" | "b", number> = { a: 1, b: 2, c: 3 };
            """);
        Assert.Contains(errors, e => e.Contains("Object literal property 'c' does not exist"));
    }

    [Fact]
    public async Task KeyofAndAliasKeys()
    {
        Assert.Equal("5", await Rt08Harness.Run<string>("""
            interface P { x: number; y: number }
            type Dir = "n" | "s";
            export function main(): string {
                const lens: Record<keyof P, number> = { x: 2, y: 3 };
                const d: Record<Dir, number> = { n: 0, s: 0 };
                return "" + (lens.x + lens.y + d.n);
            }
            """));
    }

    [Fact]
    public void WrongValueAndKeyDiagnostics()
    {
        Assert.Contains(Rt08Harness.Errors("const r: Record<string, string> = { a: 1 };"),
            e => e.Contains("Property 'a': cannot assign"));
        Assert.Contains(Rt08Harness.Errors("""
            const r: Record<string, string> = { a: "x" };
            const v = r[true];
            """), e => e.Contains("not compatible"));
        Assert.NotEmpty(Rt08Harness.Errors("""
            const r: Record<string, string> = { a: "x" };
            r["b"] = 5;
            """));
        Assert.NotEmpty(Rt08Harness.Errors("const r: Record<boolean, string> = {};"));
        Assert.NotEmpty(Rt08Harness.Errors("const r: Record<string> = {};"));
        Assert.NotEmpty(Rt08Harness.Errors("const r: Record<string, number, number> = {};"));
    }

    [Fact]
    public void RecordsOfDifferentValueTypesDoNotMix()
    {
        Assert.NotEmpty(Rt08Harness.Errors("""
            const s: Record<string, string> = { a: "x" };
            const n: Record<string, number> = s;
            """));
        Assert.NotEmpty(Rt08Harness.Errors("""
            const s: Record<string, string> = { a: "x" };
            const n: Record<string, boolean> = s;
            """));
    }

    [Fact]
    public async Task CompoundWritesAndIncrement()
    {
        Assert.Equal("7,4", await Rt08Harness.Run<string>("""
            export function main(): string {
                const r: Record<string, int32> = { a: 1 };
                r["a"] += 6;
                const k = "b";
                r[k] = 3;
                r[k]++;
                return r["a"] + "," + r[k];
            }
            """));
    }

    [Fact]
    public async Task OptionalChainingOnNullableRecord()
    {
        Assert.Equal("1,none", await Rt08Harness.Run<string>("""
            function look(r: Record<string, number> | null): string { return "x"; }
            function lookup(r: Record<string, int32> | null, k: string): string {
                const v = r?.[k];
                return v === null || v === undefined ? "none" : "" + v;
            }
            export function main(): string {
                const r: Record<string, int32> = { a: 1 };
                return lookup(r, "a") + "," + lookup(null, "a");
            }
            """));
    }

    [Fact]
    public async Task ObjectKeysValuesAndForIn()
    {
        Assert.Equal("a,b|3|2", await Rt08Harness.Run<string>("""
            export function main(): string {
                const r: Record<string, int32> = { a: 1, b: 2 };
                let sum = 0;
                for (const k in r) { sum += r[k]; }
                return Object.keys(r).join(",") + "|" + sum + "|" + Object.keys(r).length;
            }
            """));
    }

    [Fact]
    public async Task SpreadIntoRecord()
    {
        Assert.Equal("1,2,3", await Rt08Harness.Run<string>("""
            export function main(): string {
                const base: Record<string, int32> = { a: 1, b: 2 };
                const more: Record<string, int32> = { ...base, c: 3 };
                return more["a"] + "," + more["b"] + "," + more["c"];
            }
            """));
        Assert.NotEmpty(Rt08Harness.Errors("""
            const base: Record<string, string> = { a: "x" };
            const more: Record<string, int32> = { ...base };
            """));
    }

    [Fact]
    public async Task RecordAnyAcceptsAnythingAndReadsAny()
    {
        Assert.Equal("1,s,2", await Rt08Harness.Run<string>("""
            function show(r: Record<string, any>): string { return "" + r["a"]; }
            export function main(): string {
                const r: Record<string, any> = { a: 1, b: "s" };
                const n: Record<string, number> = { a: 2 };
                return show(r) + "," + r["b"] + "," + show(n);
            }
            """));
    }

    [Fact]
    public async Task GenericRecordsAndTypeParameterKeys()
    {
        Assert.Equal("5,hi", await Rt08Harness.Run<string>("""
            function pick<T>(r: Record<string, T>, k: string): T { return r[k]; }
            function pickKey<K extends string, V>(r: Record<K, V>, k: K): V { return r[k]; }
            export function main(): string {
                return "" + (pick<number>({ a: 4 }, "a") + 1) + "," + pickKey<string, string>({ x: "hi" }, "x");
            }
            """));
    }

    [Fact]
    public async Task NestedRecordUsesExactRecordInside()
    {
        Assert.Equal("3,5", await Rt08Harness.Run<string>("""
            export function main(): string {
                const r: Record<string, Record<string, number>> = { a: { x: 3 }, b: { y: 5 } };
                return r["a"]["x"] + "," + r["b"]["y"];
            }
            """));
        Assert.Empty(Rt08Harness.Errors("""
            const r: Record<string, Record<string, boolean>> = { a: { x: true } };
            const v: boolean = r["a"]["x"];
            """));
    }

    [Fact]
    public async Task StringNumberRecordInteroperates()
    {
        Assert.Equal("2", await Rt08Harness.Run<string>("""
            function show(r: Record<string, any>): string { return "" + r["q"]; }
            export function main(): string {
                const n: Record<string, number> = { q: 2 };
                return show(n);
            }
            """));
        Assert.Empty(Rt08Harness.Errors("""
            const n: Record<string, number> = { q: 2 };
            const w: Record<string, number | string> = n;
            """));
    }

    [Fact]
    public async Task UserDeclaredRecordShadowsBuiltin()
    {
        Assert.Equal("7", await Rt08Harness.Run<string>("""
            interface Record<K, V> { key: K; value: V }
            export function main(): string {
                const r: Record<string, number> = { key: "k", value: 7 };
                return "" + r.value;
            }
            """));
        Assert.Equal("3", await Rt08Harness.Run<string>("""
            class Record<K, V> { constructor(public k: K, public v: V) { } }
            export function main(): string {
                const r = new Record<string, int32>("a", 3);
                return "" + r.v;
            }
            """));
    }
}
