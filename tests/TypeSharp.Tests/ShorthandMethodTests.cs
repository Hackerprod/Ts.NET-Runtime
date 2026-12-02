using Xunit;

namespace TypeSharp.Tests;

// RT-08: object-literal shorthand methods are sugar for `name: function(...) {...}`.
public sealed class ShorthandMethodTests
{
    private const string Conn = "class Conn { id: number = 1; }\n";

    [Fact]
    public async Task ShorthandMethodCallsAndAsyncMethodsRun()
    {
        Assert.Equal("2", await Rt08Harness.Run<string>(Conn + """
            const h = { open(c: Conn) { return c.id + 1; } };
            export function main(): string { return "" + h.open(new Conn()); }
            """));
        Assert.Equal("5", await Rt08Harness.Run<string>("""
            const o = { async f(a: number): Promise<number> { return a + 2; } };
            export async function main(): Promise<string> { return "" + (await o.f(3)); }
            """));
    }

    [Fact]
    public async Task ParametersAreContextuallyTypedFromTheInterfaceMember()
    {
        Assert.Equal("2", await Rt08Harness.Run<string>(Conn + """
            interface H { open(c: Conn): number }
            export function main(): string {
                const h: H = { open(c) { return c.id + 1; } };
                return "" + h.open(new Conn());
            }
            """));
        Assert.Equal("7", await Rt08Harness.Run<string>("""
            interface G { map<T>(x: T): T; tag?(s: string): string }
            export function main(): string {
                const g: G = { map(x) { return x; } };
                const n: number = g.map<number>(7);
                return "" + n;
            }
            """));
    }

    [Fact]
    public async Task ComputedStringAndNumericNamesAndGenerics()
    {
        Assert.Equal("3,4,5,6", await Rt08Harness.Run<string>("""
            const k = "z";
            const o: any = { [k]() { return 3; }, "a-b"() { return 4; }, 7() { return 5; }, id<T>(x: T): T { return x; } };
            export function main(): string {
                const a: any = o.z(); const b: any = o["a-b"](); const c: any = o[7](); const d: any = o.id(6);
                return "" + a + "," + b + "," + c + "," + d;
            }
            """));
    }

    [Fact]
    public async Task GetSetAsyncRemainOrdinaryNames()
    {
        Assert.Equal("1,2,3", await Rt08Harness.Run<string>("""
            const o = { get: 1, set: 2, async: 3 };
            export function main(): string { return "" + o.get + "," + o.set + "," + o.async; }
            """));
        Assert.Equal("4,5,6", await Rt08Harness.Run<string>("""
            const o = { get() { return 4; }, set() { return 5; }, async() { return 6; } };
            export function main(): string { return "" + o.get() + "," + o.set() + "," + o.async(); }
            """));
        Assert.Equal("8", await Rt08Harness.Run<string>("""
            const get = 8;
            const o = { get };
            export function main(): string { return "" + o.get; }
            """));
    }

    [Fact]
    public void AccessorsAndGeneratorMethodsGetOneClearDiagnostic()
    {
        var getter = Rt08Harness.Errors("const o = { get v(): number { return 1; } };");
        Assert.Equal(["Accessors ('get'/'set') in object literals are not supported"], getter);
        var setter = Rt08Harness.Errors("const o = { set v(x: number) { } };");
        Assert.Equal(["Accessors ('get'/'set') in object literals are not supported"], setter);
        var generator = Rt08Harness.Errors("const o = { *g() { yield 1; } };");
        Assert.Equal(["Generator methods in object literals are not supported"], generator);
        var asyncGenerator = Rt08Harness.Errors("const o = { async *g() { yield 1; } };");
        Assert.Equal(["Generator methods in object literals are not supported"], asyncGenerator);
    }

    [Fact]
    public void ThisInsideShorthandMethodIsADiagnostic()
    {
        var errors = Rt08Harness.Errors("const o = { n: 5, get2(): number { return this.n; } };");
        Assert.Contains(errors, e => e.StartsWith("'this' inside an object literal method is not supported yet"));
        // an arrow inside shares the method's `this`; a nested ordinary function expression owns its own
        errors = Rt08Harness.Errors("const o = { m() { const f = () => this; return 1; } };");
        Assert.Contains(errors, e => e.StartsWith("'this' inside an object literal method"));
        errors = Rt08Harness.Errors("const o = { n: 1, f: function(): number { return this.n; } };");
        Assert.DoesNotContain(errors, e => e.Contains("object literal method"));
    }

    [Fact]
    public void NoSelfNameBindingAndExistingDiagnosticsPreserved()
    {
        // `open` inside the body must not resolve to the method itself
        var errors = Rt08Harness.Errors("const o = { open() { return open(); } };");
        Assert.Contains(errors, e => e.Contains("Undefined symbol: 'open'"));

        errors = Rt08Harness.Errors(Conn + """
            interface H { open(c: Conn): number }
            const bad: H = { open(c: string) { return 1; } };
            """);
        Assert.NotEmpty(errors);
        errors = Rt08Harness.Errors(Conn + """
            interface H { open(c: Conn): number }
            const extra: H = { open(c: Conn) { return 1; }, close() { return 2; } };
            """);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public async Task OptionalInterfaceMethodAbsentAndPresent()
    {
        Assert.Equal("-1,5", await Rt08Harness.Run<string>("""
            interface H { open?(c: number): number }
            function call(h: H): number { if (h.open !== undefined) return h.open(5); return -1; }
            export function main(): string {
                const a: H = {};
                const b: H = { open(c) { return c; } };
                return "" + call(a) + "," + call(b);
            }
            """));
    }
}
