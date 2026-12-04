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

    // A method inherited by name, with the declaring class run first (an image without the class tables
    // needs that order).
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
        { "same_name_local_classes", """
            class B { m(): string { return "B"; } }
            function f(x: any): string { return x.m(); }
            function g(): string { class C { m(): string { return "g"; } } return new C().m(); }
            function h(): string { class C extends B {} return f(new B()) + f(new C()); }
            export function run(): string { return g() + h(); }
            """, "gBB" },
        { "same_name_local_classes_generic_base", """
            class G<T> { m(): string { return "G"; } }
            function f(x: any): string { return x.m(); }
            function g(): string { class C { m(): string { return "g"; } } return new C().m(); }
            function h(): string { class C extends G<number> {} return f(new G<number>()) + f(new C()); }
            export function run(): string { return g() + h(); }
            """, "gGG" },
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
        // Node: "Bc"
        { "same_name_override", """
            class B { m(): string { return "B"; } }
            function f(x: any): string { return x.m(); }
            function g(): string { class C {} return ""; }
            function h(): string { class C extends B { m(): string { return "c"; } } return f(new B()) + f(new C()); }
            export function run(): string { return g() + h(); }
            """, "BB" },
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

    // As an image of eb6e1c6, without the class tables: inherited methods keep working through the site.
    // Without the static mark as well, a static method named after the subclass replaces them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImagesWithoutTheClassTables(bool withoutStaticMark)
    {
        string[] marks = withoutStaticMark ? [InstanceMark, TableMark, StaticMark] : [InstanceMark, TableMark];
        foreach (var row in Inherited)
        {
            var (source, expected) = ((string)row[1], (string)row[2]);
            if (withoutStaticMark && (string)row[0] == "static_in_a_grandchild")
                expected = "BSB";
            Assert.Equal(expected, Run(await ImageAsync(source, marks)));
        }
        var unrelated = ByReceiver.First(row => (string)row[0] == "unrelated_classes");
        Assert.Equal("43", Run(await ImageAsync((string)unrelated[1], marks)));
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

    [Fact]
    public async Task PrivateClassesOfUnrelatedModulesThatShareAName()
    {
        const string zzz = """
            class Item { describe(): string { return "ZZZ"; } }
            export function z(): string { return new Item().describe(); }
            """;
        const string two = """
            class Shape { describe(): string { return "shape"; } }
            class Item extends Shape {}
            function show(x: any): string { return x.describe() + ";"; }
            export function two(): string { return show(new Shape()) + show(new Item()); }
            """;
        const string app = """
            import { z } from "./zzz";
            import { two } from "./two";
            export function run(): string { return two() + z(); }
            """;
        Assert.Equal("shape;shape;ZZZ", await RunAsync(("zzz.ts", zzz), ("two.ts", two), ("app.ts", app)));
    }

    // Anonymous class expressions are numbered per module, so their names repeat.
    [Fact]
    public async Task AnonymousClassExpressionsOfTwoModules()
    {
        const string one = """
            class Base { run(): string { return "base"; } }
            const K = class extends Base {};
            function f(x: any): string { return x.run(); }
            export function one(): string { return f(new Base()) + "," + f(new K()); }
            """;
        const string two = """
            const M = class { run(): string { return "OTHER"; } };
            export function two(): string { return new M().run(); }
            """;
        const string app = """
            import { one } from "./one";
            import { two } from "./two";
            export function run(): string { return one() + "," + two(); }
            """;
        Assert.Equal("base,base,OTHER", await RunAsync(("one.ts", one), ("two.ts", two), ("app.ts", app)));
    }

    private const string OtherHandler = """
        class Handler { run(): string { return "OTHER"; } }
        export function make(): any { return new Handler(); }
        """;

    private const string AppAlone = """
        import { make } from "./other";
        class Base { run(): string { return "base"; } }
        function f(x: any): string { return x.run(); }
        export function run(): string { return f(new Base()) + "," + f(make()); }
        """;

    private const string AppWithHandler = """
        import { make } from "./other";
        class Base { run(): string { return "base"; } }
        class Handler extends Base {}
        function f(x: any): string { return x.run(); }
        export function run(): string { make(); return f(new Base()) + "," + f(new Handler()); }
        """;

    // A reload that makes a name repeated, or unique again, replaces the unchanged module that
    // declares it. A module with pending changes keeps its marks and is reported.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReloadingChangesWhetherAClassNameIsShared(bool otherPending)
    {
        var dir = Directory.CreateTempSubdirectory("ts-rt97-");
        try
        {
            void Write(string name, string text) => File.WriteAllText(Path.Combine(dir.FullName, name + ".ts"), text);
            Write("other", OtherHandler);
            Write("app", AppAlone);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            var errors = new List<string>();
            runtime.ReloadError += (_, e) => errors.Add(e.ModuleName);
            Task<bool> Reload(string name) => runtime.ReloadAsync(Path.Combine(dir.FullName, name + ".ts"));
            Assert.Equal("base,OTHER", await runtime.InvokeAsync<string>("app", "run"));

            if (otherPending)
                Write("other", OtherHandler + "\nexport const edited: number = 1;");
            Write("app", AppWithHandler);
            Assert.True(await Reload("app"));
            Assert.Equal(otherPending ? "base,OTHER" : "base,base", await runtime.InvokeAsync<string>("app", "run"));
            Assert.Equal(otherPending ? new[] { "other" } : Array.Empty<string>(), errors);
            if (otherPending)
            {
                Assert.True(await Reload("other"));
                Assert.Equal("base,base", await runtime.InvokeAsync<string>("app", "run"));
            }

            errors.Clear();
            Write("app", AppAlone);
            Assert.True(await Reload("app"));
            Assert.Equal("base,OTHER", await runtime.InvokeAsync<string>("app", "run"));
            Assert.Empty(errors);
        }
        finally { dir.Delete(recursive: true); }
    }

    // An image compiled before either mark existed: another class of the same name supplies the method.
    [Fact]
    public async Task ImagesWithoutTheSharedNameMark()
    {
        var row = Inherited.First(r => (string)r[0] == "same_name_local_classes");
        Assert.Equal("gBg", Run(await ImageAsync((string)row[1], InstanceMark, TableMark, SharedMark)));
    }

    private const string StaticMark = "\u0001TSNET.RT97/static";
    private const string SharedMark = "\u0001TSNET.RT97/shared";
    private const string InstanceMark = "\u0001TSNET.RT97/method";
    private const string TableMark = "\u0001TSNET.RT97/classes";

    // The image of a source, with the named method constants blanked.
    private static async Task<byte[]> ImageAsync(string source, params string[] without)
    {
        await using var runtime = await BuildAsync(("app.ts", source));
        var module = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        foreach (var function in module.Functions)
            for (int i = 0; i < function.StringConstants.Length; i++)
                if (without.Contains(function.StringConstants[i]))
                    function.StringConstants[i] = "unused";
        // A blanked table keeps its reserved name, which the reader rejects.
        if (without.Contains(TableMark))
            module = new BytecodeModule(module.Name, module.Functions
                .Where(function => !function.Name.EndsWith(TableMark, StringComparison.Ordinal)).ToArray())
            { ClassLineage = module.ClassLineage };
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
