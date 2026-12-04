using TypeSharp.Hosting;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97: a member call resolves its method from the receiver of each call. Except in Limits, every
// expected value is the output of Node for the same source.
public sealed class MemberCallResolutionTests
{
    // A site that ran one class must not run its method for another receiver.
    public static TheoryData<string, string, string> ByReceiver => new()
    {
        { "unrelated_classes", """
            class Sq { area(): number { return 4; } }
            class Ci { area(): number { return 3; } }
            interface S { area(): number }
            export function run(): string { const xs: S[] = [new Sq(), new Ci()]; let r = ""; for (const s of xs) r = r + s.area(); return r; }
            """, "43" },
        { "any_in_a_callback", """
            class A { n(): number { return 1; } }
            class B { n(): number { return 2; } }
            export function run(): string { const xs: any[] = [new B(), new A(), new B()]; return xs.map((x: any) => "" + x.n()).join(""); }
            """, "212" },
        { "union", """
            class A { m(): string { return "A"; } }
            class Z { m(): string { return "Z"; } }
            function f(x: A | Z): string { return x.m(); }
            export function run(): string { return f(new A()) + f(new Z()) + f(new A()); }
            """, "AZA" },
        { "type_parameter", """
            class A { m(): string { return "A"; } }
            class Z { m(): string { return "Z"; } }
            interface I { m(): string }
            function f<T extends I>(x: T): string { return x.m(); }
            export function run(): string { return f<A>(new A()) + f<Z>(new Z()); }
            """, "AZ" },
        { "optional_chain", """
            class A { m(): string { return "A"; } }
            class Z { m(): string { return "Z"; } }
            function f(x: any): string { return String(x?.m()); }
            export function run(): string { return f(new A()) + f(new Z()); }
            """, "AZ" },
        { "array", """
            class A { c: number = 0; join(s: string): string { return "A"; } push(n: number): number { this.c += n; return -1; } }
            function j(x: any): string { return x.join("-"); }
            function p(x: any): string { return "" + x.push(5); }
            export function run(): string { const a = new A(); const list: number[] = [1, 2]; return j(a) + j(list) + p(a) + p(list) + list.length + a.c; }
            """, "A1-2-1335" },
        { "date", """
            class A { getTime(): number { return -1; } }
            function f(x: any): string { return "" + x.getTime(); }
            export function run(): string { return f(new A()) + f(new Date(7)) + f(new A()); }
            """, "-17-1" },
        { "string_method", """
            class A { slice(n: number): string { return "A"; } }
            function f(x: any): string { return "" + x.slice(1); }
            export function run(): string { return f(new A()) + f("abc") + f(new A()); }
            """, "AbcA" },
        { "builtin_error", """
            class A { toString(): string { return "A"; } }
            function f(x: any): string { return x.toString(); }
            export function run(): string { return f(new A()) + f(new Error("m")) + f(new RangeError("r")); }
            """, "AError: mRangeError: r" },
        { "literal_without_the_member", """
            class A { m(): string { return "A"; } }
            function f(x: any): string { try { return x.m(); } catch (e: any) { return "" + (e instanceof TypeError); } }
            export function run(): string { return f(new A()) + f({ n: 1 }) + f(new A()); }
            """, "AtrueA" },
        { "literal_with_the_member", """
            class A { m(): string { return "A"; } }
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new A()) + f({ m: () => "lit" }) + f(new A()); }
            """, "AlitA" },
        { "static_in_a_subclass", """
            class B { m(): string { return "B"; } }
            class E extends B { static m(): string { return "S"; } }
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new B()) + f(new E()) + f(new B()) + E.m(); }
            """, "BBBS" },
    };

    // A method inherited by name works once the site ran the class that declares it.
    public static TheoryData<string, string, string> Inherited => new()
    {
        { "base_then_subclass", """
            class B { m(): string { return "B"; } }
            class E extends B {}
            interface I { m(): string }
            function f(i: I): string { return i.m(); }
            export function run(): string { return f(new B()) + f(new E()) + f(new E()); }
            """, "BB" + "B" },
        { "override_then_grandchild", """
            class B { m(): string { return "B"; } }
            class E extends B { m(): string { return "E"; } }
            class F extends E {}
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new E()) + f(new F()); }
            """, "EE" },
        { "between_other_receivers", """
            class B { m(): string { return "B"; } }
            class E extends B {}
            class Z { m(): string { return "Z"; } }
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new B()) + f(new Z()) + f({ m: () => "l" }) + f(new E()); }
            """, "BZlB" },
        { "generic_base", """
            class G<T> { m(): string { return "G"; } }
            class S extends G<number> {}
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new G<number>()) + f(new S()); }
            """, "GG" },
        { "class_expression_base", """
            const K = class Base { m(): string { return "K"; } };
            class S extends K {}
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new K()) + f(new S()); }
            """, "KK" },
        { "local_classes", """
            class B { m(): string { return "B"; } }
            function f(x: any): string { return x.m(); }
            export function run(): string { class E extends B {} return f(new B()) + f(new E()); }
            """, "BB" },
        { "error_subclass", """
            class AppError extends Error { toString(): string { return "mine"; } code(): string { return "c"; } }
            class NotFound extends AppError {}
            function f(x: any): string { return x.toString() + x.code(); }
            export function run(): string { return f(new AppError("a")) + f(new NotFound("b")); }
            """, "minecminec" },
        { "generator_and_this", """
            class B { n(): string { return "n"; } run(): string { const self: any = this; return self.n(); } }
            class E extends B {}
            function* g(): Generator<string> { yield new B().run(); yield new E().run(); }
            export function run(): string { let r = ""; for (const s of g()) r += s; return r; }
            """, "nn" },
        { "static_in_a_grandchild", """
            class B { m(): string { return "B"; } }
            class E extends B {}
            class F extends E { static m(): string { return "S"; } }
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new B()) + f(new F()) + f(new E()); }
            """, "BBB" },
    };

    // What still differs from Node.
    public static TheoryData<string, string, string> Limits => new()
    {
        // Node: "A5truesA"; these primitive methods are not callable through `any`.
        { "primitives", """
            class A { toString(): string { return "A"; } }
            function f(x: any): string { try { return x.toString(); } catch (e: any) { return "!"; } }
            export function run(): string { return f(new A()) + f(5) + f(true) + f("s") + f(new A()); }
            """, "A!!!A" },
        // Node: "A!"
        { "class_without_the_member", """
            class A { m(): string { return "A"; } }
            class Z {}
            function f(x: any): string { try { return x.m(); } catch (e) { return "!"; } }
            export function run(): string { return f(new A()) + f(new Z()); }
            """, "AA" },
        // Node: "gBB"
        { "same_name_local_classes", """
            class B { m(): string { return "B"; } }
            function f(x: any): string { return x.m(); }
            function g(): string { class C { m(): string { return "g"; } } return new C().m(); }
            function h(): string { class C extends B {} return f(new B()) + f(new C()); }
            export function run(): string { return g() + h(); }
            """, "gBg" },
        // Node: "BB"
        { "static_before_any_other_receiver", """
            class B { m(): string { return "B"; } }
            class E extends B { static m(): string { return "S"; } }
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new E()) + f(new B()); }
            """, "SB" },
    };

    [Theory]
    [MemberData(nameof(ByReceiver))]
    [MemberData(nameof(Inherited))]
    [MemberData(nameof(Limits))]
    public async Task FromSource(string name, string source, string expected)
    {
        _ = name;
        Assert.Equal(expected, await RunAsync(("app.ts", source)));
    }

    [Theory]
    [MemberData(nameof(ByReceiver))]
    [MemberData(nameof(Inherited))]
    public async Task FromASerializedImage(string name, string source, string expected)
    {
        _ = name;
        Assert.Equal(expected, Run(await ImageAsync(source)));
    }

    // An image compiled before the static mark existed: inherited methods keep working, and a static
    // method named after the subclass replaces the inherited one.
    [Fact]
    public async Task ImagesWithoutTheStaticMark()
    {
        foreach (var row in Inherited)
        {
            var (source, expected) = ((string)row[1], (string)row[2]);
            if ((string)row[0] == "static_in_a_grandchild")
                expected = "BSB";
            Assert.Equal(expected, Run(await ImageAsync(source, withoutStaticMark: true)));
        }
        var unrelated = ByReceiver.First(row => (string)row[0] == "unrelated_classes");
        Assert.Equal("43", Run(await ImageAsync((string)unrelated[1], withoutStaticMark: true)));
    }

    [Fact]
    public async Task ReceiversFromOtherModules()
    {
        const string shapes = """
            export interface S { area(): number }
            export class Sq { area(): number { return 4; } }
            export class Sub extends Sq {}
            export function total(xs: S[]): string { let r = ""; for (const x of xs) r += x.area(); return r; }
            """;
        const string app = """
            import { S, Sq, Sub, total } from "./shapes";
            class Ci { area(): number { return 3; } }
            export function run(): string { return total([new Sq(), new Ci(), new Sub()]); }
            """;
        Assert.Equal("434", await RunAsync(("shapes.ts", shapes), ("app.ts", app)));
    }

    private static async Task<byte[]> ImageAsync(string source, bool withoutStaticMark = false)
    {
        await using var runtime = await BuildAsync(("app.ts", source));
        var module = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        if (withoutStaticMark)
            foreach (var function in module.Functions)
                for (int i = 0; i < function.StringConstants.Length; i++)
                    if (function.StringConstants[i] == "\u0001TSNET.RT97/static")
                        function.StringConstants[i] = "unused";
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, module);
        return stream.ToArray();
    }

    private static string? Run(byte[] image)
    {
        var module = BytecodeSerializer.Deserialize(new MemoryStream(image));
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        foreach (var name in module.FunctionIndex.Keys.Where(n => n.StartsWith("$module_init_", StringComparison.Ordinal)))
            vm.Execute(module, name, context: context);
        return vm.Execute(module, "run", context: context)?.ToString();
    }
}
