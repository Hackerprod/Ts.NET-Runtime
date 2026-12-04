using TypeSharp.Hosting;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97: a derived class initializes its parameter properties and fields when `super()` returns. Every
// expected value is the output of Node running the JavaScript tsc emits for ES2020.
public sealed class DerivedSuperInitializationTests
{
    private const string Log = """
        let log: string = "";
        function t(s: string): string { log += s; return s; }

        """;

    public static TheoryData<string, string, string> Calls => new()
    {
        { "statements_before_super_and_a_field_written_by_the_override", """
            class A { constructor() { this.setup(); } setup(): void {} }
            class B extends A { x: number = 0; constructor(n: number) { const k = n * 2; super(); } setup(): void { this.x = 5; } }
            export function run(): string { return "" + new B(1).x; }
            """, "0" },
        { "order_around_super", Log + """
            class A { constructor() { t("A"); } }
            class B extends A { x: string = t("x"); y: string = t("y"); constructor() { t("1"); super(); t("2"); } }
            export function run(): string { new B(); return log; }
            """, "1Axy2" },
        { "parameter_property_written_by_the_override", """
            class A { constructor() { this.setup(); } setup(): void {} }
            class B extends A { constructor(public x: number) { super(); } setup(): void { this.x = 5; } }
            export function run(): string { return "" + new B(1).x; }
            """, "1" },
        { "parameter_property_read_by_the_override", """
            class P { constructor() { this.hook(); } hook(): void {} }
            class Q extends P { seen: string = "i"; constructor(private n: number) { super(); } hook(): void { this.seen = "" + this.n; }
              get(): string { return this.seen + "," + this.n; } }
            export function run(): string { return new Q(3).get(); }
            """, "i,3" },
        { "parameter_properties_before_fields", Log + """
            class P { constructor() { this.hook(); } hook(): void {} }
            class Q extends P { y: string = this.read("y"); constructor(public x: number, readonly w: number = 7) { t("a"); super(); t("b" + this.x + this.w); }
              read(s: string): string { t(s + this.x); return "r"; } hook(): void { t("h" + this.x + this.y); } }
            export function run(): string { new Q(3); return log; }
            """, "ahundefinedundefinedy3b37" },
        { "field_reading_a_parameter_property", """
            class P {}
            class Q extends P { y: string = "" + this.x; z: number = 2; constructor(public x: number) { super(); } }
            export function run(): string { const q = new Q(3); return q.y + "," + q.x + "," + q.z; }
            """, "3,3,2" },
        { "parameter_properties_and_field_order", """
            class A { constructor(public id: number) {} }
            class Q extends A { tag: string = "" + this.id; constructor(public code: number, public id: number) { super(7); } }
            export function run(): string { const q = new Q(1, 2); return Object.keys(q).join(",") + "|" + q.tag + "|" + q.id; }
            """, "id,code,tag|2|2" },
        { "parameter_assigned_before_super", Log + """
            class A { constructor(v: number) { t("A" + v); } }
            class B extends A { f: string = t("f"); constructor(public n: number) { let s = 0; for (let i = 0; i < 3; i++) s += i;
              const g = () => { n = n + 10; }; g(); super(s + n); } }
            export function run(): string { const b = new B(1); return log + "," + b.n; }
            """, "A14f,11" },
        { "arrow_over_this_declared_before_super", """
            class A {}
            class B extends A { f: number = 3; constructor() { const g = () => this.f; (super()); this.f = g() + 1; } }
            export function run(): string { return "" + new B().f; }
            """, "4" },
        { "returns_that_do_not_skip_super", """
            class A {}
            class B extends A { f: number = 1; constructor(c: boolean) { function h(): number { return 6; } const g = (): number => { return h(); };
              const v = g(); super(); if (c) return; this.f += v; } }
            export function run(): string { return "" + new B(true).f + new B(false).f; }
            """, "17" },
        { "three_levels", Log + """
            class A { a: string = t("a"); constructor(public p: number) { t("A" + this.p); this.h(); } h(): void {} }
            class B extends A { b: string = t("b"); constructor(public q: number) { t("1"); super(q + 1); t("B"); } h(): void { t("h" + this.p); } }
            class C extends B { c: string = t("c"); constructor(public r: number) { t("2"); super(r + 1); t("C" + this.b + this.q); } h(): void { t("H" + this.q + this.r); } }
            export function run(): string { new C(1); return log; }
            """, "21aA3Hundefinedundefinedb" + "BcCb2" },
        { "implicit_constructors", """
            class A { constructor() { this.h(); } h(): void {} }
            class B extends A { b: number = 1; }
            class C extends B { c: number = 2; h(): void { this.b = 7; this.c = 8; } }
            export function run(): string { const c = new C(); return "" + c.b + c.c; }
            """, "12" },
        { "error_subclass", """
            class Failure extends Error { code: number = 4; constructor(m: string) { const p = "p:" + m; super(p); } }
            class Coded extends Error { tag: string = "t"; constructor(public n: number) { if (n < 0) throw new Error("neg"); super("m" + n); } }
            class Plain extends Error { code: number = 3; constructor(message: string) { super(message); } }
            export function run(): string { const f = new Failure("x"); const c = new Coded(2); const p = new Plain("hi");
              return f.message + f.code + (f instanceof Error) + c.message + c.n + c.tag + p.message + p.code; }
            """, "p:x4truem22thi3" },
        { "builtin_error_family", """
            class Bad extends RangeError { n: number = 1; constructor(public k: string) { const z = k + "!"; super(z); } }
            class Worse extends Bad { m: string = this.message + "?"; }
            export function run(): string { const e = new Worse("a"); return e.message + e.k + e.n + e.m; }
            """, "a!a1a!?" },
        { "base_without_constructor", """
            class A { s(): string { return "s"; } }
            class B extends A { f: string = "f"; constructor(public n: number) { const q = 1; super(); } }
            class C extends B { g: string = "g" + this.n; }
            export function run(): string { const c = new C(2); return c.f + c.n + c.g + c.s(); }
            """, "f2g2s" },
        { "super_anywhere_without_members", """
            class A { constructor(public v: number) {} }
            class B extends A { constructor(c: boolean) { if (c) { super(1); } else { super(2); } } }
            class D extends A { constructor() { try { super(3); } finally {} } }
            export function run(): string { return "" + new B(true).v + new B(false).v + new D().v; }
            """, "123" },
        { "classes_declared_inside_the_constructor", """
            class A {}
            class B extends A { f: number = 1; constructor() { super(); class I extends A { g: number = 2; constructor() { const q = 1; super(); } } this.f += new I().g; } }
            export function run(): string { return "" + new B().f; }
            """, "3" },
        { "throwing_super_runs_no_initializer", Log + """
            class A { constructor() { throw new Error("no"); } }
            class B extends A { f: string = t("f"); constructor() { t("1"); super(); } }
            export function run(): string { try { new B(); } catch (e) { t("c"); } return log; }
            """, "1c" },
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
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, runtime.ActiveGeneration!.Modules["app"].Bytecode);
        stream.Position = 0;
        var image = BytecodeSerializer.Deserialize(stream);
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        foreach (var init in image.FunctionIndex.Keys.Where(n => n.StartsWith("$module_init_", StringComparison.Ordinal)))
            vm.Execute(image, init, context: context);
        Assert.Equal(expected, vm.Execute(image, "run", context: context)?.ToString());
    }

    // A class without `extends` keeps assigning its parameter properties first.
    [Fact]
    public async Task ABaseClassAssignsParameterPropertiesBeforeItsFields() =>
        Assert.Equal("3", await RunAsync(("app.ts", """
            class C { y: string = "" + this.x; constructor(private x: number) {} get(): string { return this.y; } }
            export function run(): string { return new C(3).get(); }
            """)));

    [Fact]
    public async Task AcrossModules() =>
        Assert.Equal("01", await RunAsync(
            ("base.ts", "export class A { constructor() { this.setup(); } setup(): void {} }"),
            ("app.ts", """
                import { A } from "./base";
                class B extends A { x: number = 0; constructor(public y: number) { const k = 1; super(); } setup(): void { this.x = 5; this.y = 6; } }
                export function run(): string { const b = new B(1); return "" + b.x + b.y; }
                """)));

    private const string Single = "needs a single 'super(...)' call";
    private const string Early = "cannot return before 'super(...)'";

    // tsc rejects every one but `twice`, `root_then_nested` and `early_return`, which throw in Node on
    // some path or leave an object without its members.
    [Theory]
    [InlineData("f: number = 1; constructor(c: boolean) { if (c) { super(); } else { super(); } }", Single)]
    [InlineData("constructor(public x: number) { try { super(); } finally {} }", Single)]
    [InlineData("f: number = 1; constructor() { { super(); } }", Single)]
    [InlineData("f: number = 1; constructor() { super(), this.f++; }", Single)]
    [InlineData("f: number = 1; constructor() { const g = () => super(); g(); }", Single)]
    [InlineData("f: number = 1; constructor() { super(); super(); }", Single)]
    [InlineData("f: number = 1; constructor(c: boolean) { super(); if (c) super(); }", Single)]
    [InlineData("f: number = 1; constructor(c: boolean) { if (c) { super(); return; } super(); }", Single)]
    [InlineData("f: number = 1; constructor(c: boolean) { if (c) return; super(); }", Early)]
    public async Task ASuperThatCannotPlaceTheMembersIsAnError(string members, string error) =>
        Assert.Contains(error, await BuildErrorAsync(("app.ts",
            "class A {}\nclass B extends A { " + members + " }\nexport function run(): string { return \"\"; }")));

    [Fact]
    public async Task ReloadingPlacesTheMembersAfterSuper()
    {
        const string Base = "export class A { constructor() { this.setup(); } setup(): void {} }";
        const string App = """
            import { A } from "./base";
            class B extends A { MEMBERS constructor(n: number) { const k = n; super(); } setup(): void { (this as any).x = 5; } }
            export function run(): string { return "" + (new B(1) as any).x; }
            """;
        var directory = Directory.CreateTempSubdirectory("ts-rt97-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "base.ts"), Base);
            var app = Path.Combine(directory.FullName, "app.ts");
            File.WriteAllText(app, App.Replace("MEMBERS", ""));
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            Assert.Equal("5", await runtime.InvokeAsync<string>("app", "run"));
            File.WriteAllText(app, App.Replace("MEMBERS", "x: number = 2;"));
            Assert.True(await runtime.ReloadAsync(app));
            Assert.Equal("2", await runtime.InvokeAsync<string>("app", "run"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
