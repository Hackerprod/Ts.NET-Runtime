using TypeSharp.Hosting;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97: `super()` when the base class has no constructor. Every expected value is the output of Node,
// except the rows of `Unfollowed`, which are a documented limit.
public sealed class DerivedSuperConstructorTests
{
    public static TheoryData<string, string, string> Calls => new()
    {
        { "base_without_constructor", """
            class A { m(): string { return "A"; } }
            class B extends A { r: string; constructor() { super(); this.r = this.m(); } }
            export function run(): string { return new B().r; }
            """, "A" },
        { "every_level_without_constructor", """
            class A { m(): string { return "A"; } }
            class B extends A {}
            class C extends B { r: string; constructor() { super(); this.r = this.m(); } }
            class D extends C { constructor() { super(); this.r += "d"; } }
            export function run(): string { return new C().r + new D().r; }
            """, "AAd" },
        { "explicit_constructors_over_no_constructor", """
            class A {}
            class B extends A { s: string; constructor() { super(); this.s = "b"; } }
            class C extends B { constructor() { super(); this.s += "c"; } }
            export function run(): string { return new C().s + new B().s; }
            """, "bcb" },
        { "field_initializers_only", """
            class A { x: string = "x"; }
            class M extends A {}
            class N extends M { y: string = "y"; }
            class B extends N { constructor() { super(); this.y += this.x; } }
            export function run(): string { return new B().y; }
            """, "yx" },
        { "implicit_derived", """
            class A {}
            class B extends A {}
            class C extends B { z: string = "z"; }
            class D extends C { constructor() { super(); this.z += "d"; } }
            export function run(): string { return new C().z + new D().z + (new B() instanceof A); }
            """, "zzdtrue" },
        { "arguments_without_a_constructor_to_take_them", """
            class A {}
            let n = 0;
            function next(): number { n = n + 1; return n; }
            class B extends A { r: string = "r"; constructor() { super(next(), next()); } }
            export function run(): string { return new B().r + n; }
            """, "r2" },
        { "local_class_value_and_branches", """
            class A {}
            class B extends A { r: string; constructor(x: number) { if (x > 0) { super(); } else { super(); } this.r = "r"; } }
            function f(): string { class L { m(): string { return "L"; } } class K extends L { constructor() { super(); } } return new K().m(); }
            export function run(): string { const V = B; return new V(1).r + new B(0).r + f(); }
            """, "rrL" },
        { "class_expression_below_a_base", """
            class A { m(): string { return "A"; } }
            export function run(): string { const K = class extends A { constructor() { super(); } }; return new K().m(); }
            """, "A" },
        { "error_bases", """
            class E extends Error {}
            class F extends E { constructor() { super("f"); } }
            class Error2 { m(): string { return "u"; } }
            export function run(): string { return new F().message + (new F() instanceof Error) + new F().name; }
            """, "ftrueError" },
        { "user_class_taking_a_builtin_name", """
            class RangeError { m(): string { return "u"; } }
            class Mid extends RangeError {}
            class B extends Mid { constructor() { super(); } }
            export function run(): string { return new B().m(); }
            """, "u" },
        { "many_instances", """
            class A {}
            class B extends A {}
            class C extends B { n: number; constructor(i: number) { super(); this.n = i; } }
            export function run(): string { let t = 0; for (let i = 0; i < 2000; i++) t += new C(i).n; return "" + t; }
            """, "1999000" },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task FromSource(string name, string source, string expected)
    {
        _ = name;
        Assert.Equal(expected, await RunAsync(("app.ts", source)));
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task FromASerializedImage(string name, string source, string expected)
    {
        _ = name;
        await using var runtime = await BuildAsync(("app.ts", source));
        Assert.Equal(expected, RunImage(runtime.ActiveGeneration!.Modules["app"].Bytecode));
    }

    private static string? RunImage(BytecodeModule image)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, image);
        stream.Position = 0;
        var loaded = BytecodeSerializer.Deserialize(stream);
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        foreach (var name in loaded.FunctionIndex.Keys.Where(n => n.StartsWith("$module_init_", StringComparison.Ordinal)))
            vm.Execute(loaded, name, context: context);
        return vm.Execute(loaded, "run", context: context)?.ToString();
    }

    [Fact]
    public async Task AcrossModules()
    {
        Assert.Equal("Ab", await RunAsync(
            ("base.ts", "export class A { m(): string { return \"A\"; } }"),
            ("mid.ts", "import { A } from \"./base\"; export class M extends A {}"),
            ("app.ts", """
                import { M } from "./mid";
                import { A } from "./base";
                class B extends M { r: string; constructor() { super(); this.r = this.m(); } }
                class C extends A { r: string = "b"; constructor() { super(); } }
                export function run(): string { return new B().r + new C().r; }
                """)));
    }

    // The runtime cannot tell which declaration a repeated name or a generic base is.
    [Theory]
    [InlineData("""
        function f(): string { class A {} class B extends A { constructor() { super(); } } new B(); return "f"; }
        function g(): string { class A {} return "g"; }
        export function run(): string { return f() + g(); }
        """, "Function 'A::.ctor' not found")]
    [InlineData("""
        class G<T> {}
        class A extends G<number> {}
        class B extends A { constructor() { super(); } }
        export function run(): string { new B(); return ""; }
        """, "Function 'A::.ctor' not found")]
    public async Task Unfollowed(string source, string error)
    {
        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(("app.ts", source)));
        Assert.Contains(error, thrown.Message);
    }

    private const string Plain = "export class A { m(): string { return \"A\"; } }";
    private const string WithConstructor =
        "export class A { constructor() { const self: any = this; self.v = \"v\"; } m(): string { return \"A\"; } }";
    private const string Read = "export function run(): string { const b: any = new B(); return \"\" + b.v + b.m(); }";
    private const string Explicit = "import { A } from \"./base\"; class B extends A { constructor() { super(); } } " + Read;
    private const string Implicit = "import { A } from \"./base\"; class B extends A {} " + Read;
    private const string Fields = "import { A } from \"./base\"; class B extends A { w: string = \"w\"; } " + Read;
    private const string Through = "import { M } from \"./mid\"; class B extends M { constructor() { super(); } } " + Read;
    private const string Mid = "import { A } from \"./base\"; export class M extends A {}";

    // The files before, the file the reload writes, and what run() answers before and after.
    public static TheoryData<string, string, string, string, string, string, string> Reloads => new()
    {
        { "gained_below_super", Plain, Mid, Explicit, "base", WithConstructor, "undefinedA>vA" },
        { "lost_below_super", WithConstructor, Mid, Explicit, "base", Plain, "vA>undefinedA" },
        { "gained_below_an_implicit_class", Plain, Mid, Implicit, "base", WithConstructor, "undefinedA>vA" },
        { "lost_below_an_implicit_class", WithConstructor, Mid, Implicit, "base", Plain, "vA>undefinedA" },
        { "gained_below_field_initializers", Plain, Mid, Fields, "base", WithConstructor, "undefinedA>vA" },
        { "lost_below_field_initializers", WithConstructor, Mid, Fields, "base", Plain, "vA>undefinedA" },
        { "gained_two_modules_below", Plain, Mid, Through, "base", WithConstructor, "undefinedA>vA" },
        { "lost_two_modules_below", WithConstructor, Mid, Through, "base", Plain, "vA>undefinedA" },
        { "gained_by_the_middle_class", Plain, Mid, Through, "mid",
            "import { A } from \"./base\"; export class M extends A { constructor() { super(); const self: any = this; self.v = \"m\"; } }",
            "undefinedA>mA" },
        { "gains_a_parameter",
            "export class A { v: string; constructor(a: string = \"a\") { this.v = a; } m(): string { return \"A\"; } }", Mid,
            "import { A } from \"./base\"; class B extends A {} export function run(): string { return new B(\"1\").v; }", "base",
            "export class A { v: string; constructor(a: string = \"a\", b: string = \"b\") { this.v = a + b; } m(): string { return \"A\"; } }",
            "1>1b" },
    };

    [Theory]
    [MemberData(nameof(Reloads))]
    public async Task Reloading(string name, string baseSource, string mid, string app, string changed, string text,
        string expected)
    {
        _ = name;
        await using var session = await Session.StartAsync(baseSource, mid, app);
        var before = await session.RunAsync();
        await session.Reload(changed, text);
        Assert.Equal(expected, before + ">" + await session.RunAsync());
    }

    // A module with pending changes keeps its constructors, and is reported when they no longer match.
    [Theory]
    [InlineData(Implicit, Plain, WithConstructor, "undefinedA", "vA", true)]
    [InlineData(Fields, Plain, WithConstructor, "undefinedA", "vA", true)]
    [InlineData(Implicit, WithConstructor, Plain, "undefinedA", "undefinedA", true)]
    [InlineData(Explicit, Plain, WithConstructor, "vA", "vA", false)]
    [InlineData(Explicit, WithConstructor, Plain, "undefinedA", "undefinedA", false)]
    public async Task ReloadingTheBaseOfAPendingModule(string app, string before, string after, string pending,
        string reloaded, bool reported)
    {
        await using var session = await Session.StartAsync(before, Mid, app);
        session.Write("app", app + " // edited");
        await session.Reload("base", after, reported ? ["app"] : []);
        Assert.Equal(pending, await session.RunAsync());
        await session.Reload("app", app + " // reloaded");
        Assert.Equal(reloaded, await session.RunAsync());
    }

    // An unchanged module compiled again while its base has pending changes.
    [Fact]
    public async Task ReloadingWhileTheBaseIsPending()
    {
        await using var session = await Session.StartAsync(WithConstructor, Mid, Implicit);
        session.Write("base", Plain);
        await session.Reload("mid", Mid + " // edited", "app", "mid");
        await session.Reload("base", Plain);
        Assert.Equal("undefinedA", await session.RunAsync());
    }

    private sealed class Session(DirectoryInfo directory, TypeSharpRuntime runtime) : IAsyncDisposable
    {
        private readonly List<string> _errors = new();

        internal static async Task<Session> StartAsync(string baseSource, string mid, string app)
        {
            var directory = Directory.CreateTempSubdirectory("ts-rt97-");
            foreach (var (name, source) in new[] { ("base", baseSource), ("mid", mid), ("app", app) })
                File.WriteAllText(Path.Combine(directory.FullName, name + ".ts"), source);
            var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            var session = new Session(directory, runtime);
            runtime.ReloadError += (_, e) => session._errors.Add(e.ModuleName);
            return session;
        }

        internal void Write(string name, string source) =>
            File.WriteAllText(Path.Combine(directory.FullName, name + ".ts"), source);

        internal Task<string> RunAsync() => runtime.InvokeAsync<string>("app", "run");

        internal async Task Reload(string name, string source, params string[] reported)
        {
            _errors.Clear();
            Write(name, source);
            Assert.True(await runtime.ReloadAsync(Path.Combine(directory.FullName, name + ".ts")),
                string.Join(",", _errors));
            Assert.Equal(reported, _errors.Order(StringComparer.Ordinal));
        }

        public async ValueTask DisposeAsync()
        {
            await runtime.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }
}
