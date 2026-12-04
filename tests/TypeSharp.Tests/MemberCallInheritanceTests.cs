using TypeSharp.Hosting;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97: methods inherited by name. Except in Limits, every expected value is the output of Node.
public sealed class MemberCallInheritanceTests
{
    // No call site needs to have run the declaring class first.
    public static TheoryData<string, string, string> Cold => new()
    {
        { "any", """
            class B { m(): string { return "B"; } }
            class E extends B {}
            export function run(): string { const a: any = new E(); return a.m(); }
            """, "B" },
        { "interface_union_parameter_and_optional", """
            class B { m(): string { return "B"; } }
            class E extends B {}
            class Z { m(): string { return "Z"; } }
            interface I { m(): string }
            function i(x: I): string { return x.m(); }
            function u(x: E | Z): string { return x.m(); }
            function t<T extends I>(x: T): string { return x.m(); }
            function o(x: I | null): string { return String(x?.m()); }
            export function run(): string { return i(new E()) + u(new E()) + t<E>(new E()) + o(new E()) + o(null); }
            """, "BBBBundefined" },
        { "subclass_before_base", """
            class B { m(): string { return "B"; } }
            class E extends B {}
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new E()) + f(new B()) + f(new E()); }
            """, "BBB" },
        { "nearest_override_base_first", """
            class B { m(): string { return "B"; } }
            class E extends B { m(): string { return "E"; } }
            class F extends E {}
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new B()) + f(new E()) + f(new F()); }
            """, "BEE" },
        { "nearest_override_grandchild_first", """
            class B { m(): string { return "B"; } }
            class E extends B { m(): string { return "E"; } }
            class F extends E {}
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new F()) + f(new E()) + f(new B()); }
            """, "EEB" },
        { "several_levels_and_this", """
            class A { v: string = "a"; m(): string { return "A" + this.v; } }
            class B extends A {} class C extends B { v: string = "c"; } class D extends C {}
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new D()) + f(new B()); }
            """, "AcAa" },
        { "names_of_builtins", """
            class B { has(): string { return "h"; } get(): string { return "g"; } set(): string { return "s"; } map(): string { return "m"; } test(): string { return "t"; } push(): string { return "p"; } next(): string { return "n"; } }
            class E extends B {}
            export function run(): string { const a: any = new E(); return a.has() + a.get() + a.set() + a.map() + a.test() + a.push() + a.next(); }
            """, "hgsmtpn" },
        { "async_method", """
            class B { async m(): Promise<string> { await Promise.resolve(1); return "B"; } }
            class E extends B {}
            export async function run(): Promise<string> { const a: any = new E(); return await a.m(); }
            """, "B" },
        { "this_by_name_inside_the_base", """
            class B { n(): string { return "n"; } run(): string { const self: any = this; return self.n(); } }
            class E extends B {}
            export function run(): string { return new E().run(); }
            """, "n" },
        { "generator", """
            class B { v(): number { return 1; } }
            class E extends B {}
            function* g(): Generator<number> { const x: any = new E(); yield x.v(); }
            export function run(): string { let r = ""; for (const n of g()) r += n; return r; }
            """, "1" },
        { "abstract_base", """
            abstract class A { abstract m(): string; twice(): string { return "tt"; } }
            class C extends A { m(): string { return "C"; } }
            export function run(): string { const a: any = new C(); return a.m() + a.twice(); }
            """, "Ctt" },
        { "error_subclass", """
            class AppError extends Error { describe(): string { return "d:" + this.message; } toString(): string { return "mine"; } }
            class NotFound extends AppError {}
            export function run(): string { const e: any = new NotFound("x"); return e.describe() + e.toString(); }
            """, "d:xmine" },
        { "error_subclass_without_toString", """
            class A { toString(): string { return "A"; } }
            class E extends Error {}
            function f(x: any): string { return x.toString(); }
            export function run(): string { return f(new A()) + f(new E("m")); }
            """, "AError: m" },
        { "class_without_the_member", """
            class A { m(): string { return "A"; } }
            class Z {}
            class Y extends Z {}
            function f(x: any): string { try { return x.m(); } catch (e: any) { return "" + (e instanceof TypeError); } }
            export function run(): string { return f(new A()) + f(new Z()) + f(new Y()) + f(new A()); }
            """, "AtruetrueA" },
        { "static_in_a_subclass_first", """
            class B { m(): string { return "B"; } }
            class E extends B { static m(): string { return "S"; } }
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new E()) + f(new B()) + E.m(); }
            """, "BBS" },
        { "static_only", """
            class S { static m(): string { return "S"; } }
            export function run(): string { const a: any = new S(); try { return a.m(); } catch (e: any) { return "!" + S.m(); } }
            """, "!S" },
        { "own_field_hides_an_inherited_method", """
            class B { m(): string { return "B"; } }
            class E extends B {}
            function f(x: any): string { try { return x.m(); } catch (e) { return "!"; } }
            export function run(): string { const a: any = new E(); let r = f(a); a.m = 5; r += f(a); a.m = () => "F"; return r + f(a); }
            """, "B!F" },
    };

    // Chains the image cannot follow: the site's first resolution still serves them.
    public static TheoryData<string, string, string> Fallback => new()
    {
        { "generic_base", """
            class G<T> { m(): string { return "G"; } }
            class S extends G<number> {}
            class T extends S {}
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new G<number>()) + f(new S()) + f(new T()); }
            """, "GGG" },
        { "anonymous_class_expression", """
            class B { m(): string { return "B"; } }
            const K = class extends B {};
            function f(x: any): string { return x.m(); }
            export function run(): string { return f(new B()) + f(new K()); }
            """, "BB" },
        { "local_names_repeated", """
            class B { m(): string { return "B"; } }
            function f(x: any): string { return x.m(); }
            function g(): string { class C {} return ""; }
            function h(): string { class C extends B {} return f(new B()) + f(new C()); }
            export function run(): string { return g() + h(); }
            """, "BB" },
        { "local_names_repeated_with_instanceof", """
            class B { m(): string { return "B"; } }
            function f(x: any): string { return x.m(); }
            function g(): string { class C {} return ""; }
            function h(): string { class C extends B {} return f(new B()) + f(new C()) + (new B() instanceof B); }
            export function run(): string { return g() + h(); }
            """, "BBtrue" },
    };

    // What still differs from Node.
    public static TheoryData<string, string, string> Limits => new()
    {
        // Node: "G"
        { "generic_base_cold", """
            class G<T> { m(): string { return "G"; } }
            class S extends G<number> {}
            export function run(): string { const a: any = new S(); try { return a.m(); } catch (e) { return "!"; } }
            """, "!" },
        // Node: "K"
        { "class_expression_base_cold", """
            const K = class Base { m(): string { return "K"; } };
            class S extends K {}
            export function run(): string { const a: any = new S(); try { return a.m(); } catch (e) { return "!"; } }
            """, "!" },
        // Node: "B"
        { "repeated_name_cold", """
            class B { m(): string { return "B"; } }
            function g(): string { class C {} return ""; }
            function h(): string { class C extends B {} const c: any = new C(); try { return c.m(); } catch (e) { return "!"; } }
            export function run(): string { return g() + h(); }
            """, "!" },
    };

    [Theory]
    [MemberData(nameof(Cold))]
    [MemberData(nameof(Fallback))]
    [MemberData(nameof(Limits))]
    public async Task FromSource(string name, string source, string expected)
    {
        _ = name;
        Assert.Equal(expected, await RunAsync(("app.ts", source)));
    }

    [Theory]
    [MemberData(nameof(Cold))]
    [MemberData(nameof(Fallback))]
    public async Task FromASerializedImage(string name, string source, string expected)
    {
        // The probe of an async entry point returns a promise.
        if (name == "async_method")
            return;
        await using var runtime = await BuildAsync(("app.ts", source));
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, runtime.ActiveGeneration!.Modules["app"].Bytecode);
        stream.Position = 0;
        Assert.Equal(expected, Run(BytecodeSerializer.Deserialize(stream), "run"));
    }

    // Compiled by 6c6aca6, with the same bytes from eb6e1c6 (only the module name was shortened):
    //   interface I { m(): string; }
    //   class B { m(): string { return "B"; } }  class E extends B {}  class Z { m(): string { return "Z"; } }
    //   function f(i: I): string { return i.m(); }
    //   function main(): string { return f(new B()) + f(new Z()) + f(new E()); }
    // Node: "BZB". 6c6aca6 answered "BBB".
    [Fact]
    public void AnImageOfAnEarlierCompilerKeepsInheritingThroughTheSite()
    {
        var image = Convert.FromBase64String(
            "VFNCQwIAAAAIZW50cnkudHMEAAAABEI6Om0BAAAAAQAAAAAA/////wYAAAAFAAAAAHUBAAAAAUIAAAAAAAAAAAAAAAAEWjo6bQEAAAAB" +
            "AAAAAAD/////BgAAAAUAAAAAdQEAAAABWgAAAAAAAAAAAAAAAAFmAQAAAAEAAAAAAP////8PAAAAEgAAAAB3AAAAAAEAAAB1AQAAAAFt" +
            "AAAAAAAAAAAAAAAABG1haW4AAAAAAAAAAAAA/////zkAAACAAAAAAAAAAABzAQAAAAEAAACAAgAAAAAAAABzAQAAAAEAAACFgAMAAAAA" +
            "AAAAcwEAAAABAAAAhXUEAAAAAUIBZgFaAUUAAAAAAAAAAAAAAAA=");
        Assert.Equal("BZB", Run(BytecodeSerializer.Deserialize(new MemoryStream(image)), "main"));
    }

    [Fact]
    public async Task AcrossModules()
    {
        const string shapes = """
            export class Shape { name(): string { return "shape"; } }
            export function describe(x: any): string { return x.name(); }
            """;
        const string square = "import { Shape } from \"./shapes\"; export class Square extends Shape {}";
        const string app = """
            import { describe } from "./shapes";
            import { Square } from "./square";
            class Unit extends Square {}
            export function run(): string { const a: any = new Unit(); return describe(new Square()) + describe(a) + a.name(); }
            """;
        Assert.Equal("shapeshapeshape", await RunAsync(("shapes.ts", shapes), ("square.ts", square), ("app.ts", app)));
    }

    // Two declarations of a name in different modules, one of them empty: neither inherits by name,
    // and the site's first resolution serves the one that extends.
    [Fact]
    public async Task ANameRepeatedAcrossModules()
    {
        const string other = """
            export class B { m(): string { return "B"; } }
            export class C extends B {}
            export function f(x: any): string { try { return x.m(); } catch (e) { return "!"; } }
            export function cold(): string { return f(new C()); }
            """;
        const string app = """
            import { B, cold, f, C as Other } from "./other";
            class C {}
            export function run(): string { new C(); return cold() + f(new B()) + f(new Other()); }
            """;
        // Node: "BBB"
        Assert.Equal("!BB", await RunAsync(("other.ts", other), ("app.ts", app)));
    }

    // Each row: the files before, the file the reload writes, and what run() answers before and after.
    public static TheoryData<string, string, string, string, string, string> Reloads => new()
    {
        { "a_base_gains_the_method",
            "export class B {}",
            "import { B } from \"./base\"; export class E extends B {} export function run(): string { const a: any = new E(); try { return a.m(); } catch (e) { return \"!\"; } }",
            "base", "export class B { m(): string { return \"B\"; } }", "!>B" },
        { "a_subclass_gains_an_override",
            "export class B { m(): string { return \"B\"; } }",
            "import { B } from \"./base\"; export class E extends B {} export function run(): string { const a: any = new E(); return a.m(); }",
            "app", "import { B } from \"./base\"; export class E extends B { m(): string { return \"E\"; } } export function run(): string { const a: any = new E(); return a.m(); }", "B>E" },
        { "a_class_stops_extending",
            "export class B { m(): string { return \"B\"; } }",
            "import { B } from \"./base\"; export class E extends B {} export function run(): string { const a: any = new E(); try { return a.m(); } catch (e) { return \"!\"; } }",
            "app", "export class E {} export function run(): string { const a: any = new E(); try { return a.m(); } catch (e) { return \"!\"; } }", "B>!" },
    };

    [Theory]
    [MemberData(nameof(Reloads))]
    public async Task Reloading(string name, string baseSource, string appSource, string changed, string text, string expected)
    {
        _ = name;
        await using var session = await Session.StartAsync(("base", baseSource), ("app", appSource));
        var before = await session.RunAsync();
        Assert.True(await session.ReloadAsync(changed, text));
        Assert.Equal(expected, before + ">" + await session.RunAsync());
        Assert.Empty(session.Errors);
    }

    // The unchanged or pending module declares `C extends B`; the reloaded one adds and removes an
    // empty `C`. While the name is repeated, the call is not answered by the lineage.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReloadingMakesANameSharedAndUniqueAgain(bool otherPending)
    {
        const string other = """
            export class B { m(): string { return "B"; } }
            export class C extends B {}
            export function cold(): string { const a: any = new C(); try { return a.m(); } catch (e) { return "!"; } }
            """;
        const string alone = "import { cold } from \"./other\"; export function run(): string { return cold(); }";
        const string homonym = "import { cold } from \"./other\"; export function run(): string { class C {} return cold(); }";
        await using var session = await Session.StartAsync(("other", other), ("app", alone));
        Assert.Equal("B", await session.RunAsync());

        if (otherPending)
            session.Write("other", other + " export const edited: number = 1;");
        Assert.True(await session.ReloadAsync("app", homonym));
        Assert.Equal("!", await session.RunAsync());
        Assert.Equal(otherPending ? new[] { "other" } : Array.Empty<string>(), session.Errors);

        Assert.True(await session.ReloadAsync("app", alone));
        Assert.Equal("B", await session.RunAsync());
    }

    private sealed class Session(DirectoryInfo directory, TypeSharpRuntime runtime) : IAsyncDisposable
    {
        internal List<string> Errors { get; } = new();

        internal static async Task<Session> StartAsync(params (string Name, string Source)[] files)
        {
            var directory = Directory.CreateTempSubdirectory("ts-rt97-");
            foreach (var (name, source) in files)
                File.WriteAllText(Path.Combine(directory.FullName, name + ".ts"), source);
            var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            var session = new Session(directory, runtime);
            runtime.ReloadError += (_, e) => session.Errors.Add(e.ModuleName);
            return session;
        }

        internal void Write(string name, string source) =>
            File.WriteAllText(Path.Combine(directory.FullName, name + ".ts"), source);

        internal Task<string> RunAsync() => runtime.InvokeAsync<string>("app", "run");

        internal Task<bool> ReloadAsync(string name, string source)
        {
            Write(name, source);
            return runtime.ReloadAsync(Path.Combine(directory.FullName, name + ".ts"));
        }

        public async ValueTask DisposeAsync()
        {
            await runtime.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }

    private static string? Run(BytecodeModule image, string entry)
    {
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        foreach (var name in image.FunctionIndex.Keys.Where(n => n.StartsWith("$module_init_", StringComparison.Ordinal)))
            vm.Execute(image, name, context: context);
        return vm.Execute(image, entry, context: context)?.ToString();
    }
}
