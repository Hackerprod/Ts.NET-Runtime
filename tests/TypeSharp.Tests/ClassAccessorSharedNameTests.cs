using TypeSharp.Hosting;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-87: two modules may declare one class name with accessors of their own when the proof-table
// link schemes separate them (here the tagged method lane). Typed accesses keep their own class;
// by name they read `undefined`, and never run the accessors of a base through the shared name.
public sealed class ClassAccessorSharedNameTests
{
    private static Task<string> Run(string baseMembers, string aMembers, string mainMembers, string use, string extra = "") =>
        RunAsync(
            ("a.ts", $$"""
                export class B { {{baseMembers}} }
                export class C extends B { tag(s: TemplateStringsArray): string { return "a"; } {{aMembers}} }
                export class K {}
                export function fa(): string { const c = new C(); const k = new K() instanceof K; {{use.Replace("#", "5")}} }
                """),
            ("app.ts", $$"""
                import { fa, B, C as A } from "./a";
                class C extends B { tag(s: TemplateStringsArray): string { return "m"; } {{mainMembers}} }
                {{extra}}
                function fm(): string { const c = new C(); {{use.Replace("#", "6")}} }
                export function run(): string { return fa() + " " + fm(); }
                """));

    private const string Plain = "";
    private const string BaseGet = "get x(): number { return 100; }";
    private const string BaseBoth = "log: string = \"\"; get x(): number { return 100; } set x(v: number) { this.log = \"B\" + v; }";

    private static string Own(string letter, int value) =>
        "get x(): number { return " + value + "; } set x(v: number) { this.log = \"" + letter + "\" + v; }";

    [Fact]
    public async Task SharedNamesWithoutABaseAccessorReadUndefinedByNameAndKeepTypedAccess()
    {
        Assert.Equal("a10,undefined m20,undefined", await Run(Plain,
            "get x(): number { return 10; }", "get x(): number { return 20; }",
            "const e: any = c; return c.tag`q` + String(c.x) + \",\" + String(e.x);"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" + String(c instanceof B)")]
    public async Task SharedNamesNeverReadTheAccessorOfTheirBaseByName(string lineage)
    {
        var suffix = lineage.Length == 0 ? "" : "true";
        Assert.Equal($"a10,undefined{suffix} m20,undefined{suffix}", await Run(BaseGet,
            "get x(): number { return 10; }", "get x(): number { return 20; }",
            "const e: any = c; return c.tag`q` + String(c.x) + \",\" + String(e.x)" + lineage + ";"));
    }

    [Fact]
    public async Task SharedNamesNeverRunTheSetterOfTheirBaseByName()
    {
        // As before the feature, a write by name creates an own field and no setter runs.
        Assert.Equal("aA1,,5,true mM1,,6,true", await Run(BaseBoth,
            Own("A", 10), Own("M", 20),
            "c.x = 1; const typed = c.log; c.log = \"\"; const e: any = c; e.x = #; " +
            "return c.tag`q` + typed + \",\" + c.log + \",\" + String(e.x) + \",\" + String(c instanceof B);"));
    }

    [Fact]
    public async Task SubclassOfASharedNameKeepsItsOwnAccessorsOnly()
    {
        Assert.Equal("a10,true m20,true|undefined,7,B", await RunAsync(
            ("a.ts", """
                export class B { get x(): number { return 100; } get kind(): string { return "B"; } }
                export class C extends B { tag(s: TemplateStringsArray): string { return "a"; } get x(): number { return 10; } }
                export function fa(): string { const c = new C(); return c.tag`q` + String(c.x) + "," + String(c instanceof B); }
                """),
            ("app.ts", """
                import { fa, B, C as A } from "./a";
                class C extends B { tag(s: TemplateStringsArray): string { return "m"; } get x(): number { return 20; } }
                class D extends A { get y(): number { return 7; } }
                function kindOf(b: B): string { return b.kind; }
                export function run(): string {
                    const c = new C(); const d: any = new D();
                    return fa() + " " + c.tag`q` + String(c.x) + "," + String(c instanceof B) + "|" +
                        String(d.x) + "," + String(d.y) + "," + kindOf(new D());
                }
                """)));
    }

    private const string ReloadBase = "export class B { log: string = \"\"; get x(): number { return 100; } set x(v: number) { this.log = \"B\" + v; } }";

    private const string ReloadA = """
        import { B } from "./base";
        export class C extends B { tag(s: TemplateStringsArray): string { return "a"; } get x(): number { return 10; } set x(v: number) { this.log = "Ca" + v; } }
        export function fa(): string { const c = new C(); const e: any = c; const b: B = c; e.x = 5; const named = c.log; c.log = ""; b.x = 4; return c.tag`q` + named + "," + c.log; }
        """;

    private const string Alone = """
        import { fa } from "./a";
        export function run(): string { return fa(); }
        """;

    // `app` declares its own `C` without accessors: it writes and reads through `b: B` and by name.
    private const string Twice = """
        import { fa } from "./a";
        import { B } from "./base";
        class C extends B { tag(s: TemplateStringsArray): string { return "m"; } }
        function fm(): string {
            const c = new C(); const e: any = c; const b: B = c;
            const read = String(e.x) + "/" + String(b.x);
            e.x = 6; const named = c.log; c.log = ""; b.x = 7;
            return c.tag`q` + read + "," + named + "," + c.log;
        }
        export function run(): string { return fa() + " " + fm(); }
        """;

    // As a fresh compilation of the same sources: by name `C` runs no accessor (the write creates an
    // own field and `log` stays unset), typed accesses through `b: B` reach B.
    private const string TwiceResult = "aundefined,B4 mundefined/100,undefined,B7";

    [Fact]
    public async Task ReloadThatSharesANameReplacesTheUnchangedModuleThatDeclaredItFirst()
    {
        await using var project = await Reloadable.StartAsync(("base", ReloadBase), ("a", ReloadA), ("app", Alone));
        Assert.Equal("aCa5,Ca4", await project.RunAsync());

        Assert.True(await project.ReloadAsync("app", Twice));
        Assert.Empty(project.Errors);
        Assert.Equal(TwiceResult, await project.RunAsync());
        Assert.Equal(TwiceResult, await RunAsync(("base.ts", ReloadBase), ("a.ts", ReloadA), ("app.ts", Twice)));

        // The name becomes unique again: the unchanged module gets its dispatch back.
        Assert.True(await project.ReloadAsync("app", Alone));
        Assert.Empty(project.Errors);
        Assert.Equal("aCa5,Ca4", await project.RunAsync());
    }

    [Fact]
    public async Task ReloadThatChangesMarksOfAModuleWithPendingChangesReportsIt()
    {
        await using var project = await Reloadable.StartAsync(("base", ReloadBase), ("a", ReloadA), ("app", Alone));
        project.Write("a", ReloadA + "\nexport const pending: number = 1;");
        Assert.True(await project.ReloadAsync("app", Twice));
        Assert.Equal(new[] { "a" }, project.Errors);

        project.Errors.Clear();
        Assert.True(await project.ReloadAsync("a", ReloadA + "\nexport const pending: number = 2;"));
        Assert.Empty(project.Errors);
        Assert.Equal(TwiceResult, await project.RunAsync());
    }

    private const string TwoBases = """
        export class B1 { log: string = ""; get x(): number { return 100; } set x(v: number) { this.log = "B1:" + v; } }
        export class B2 { log: string = ""; get x(): number { return 200; } set x(v: number) { this.log = "B2:" + v; } }
        """;

    private const string OnlyInherits = """
        import { B1 } from "./base";
        export class C extends B1 { tag(s: TemplateStringsArray): string { return "a"; } }
        export function fa(): string { const c = new C(); const e: any = c; const x: any = e.x; e.x = 5; return c.tag`q` + String(x) + "," + String(c.log); }
        """;

    private const string OtherBase = """
        import { fa } from "./a";
        import { B2 } from "./base";
        class C extends B2 { tag(s: TemplateStringsArray): string { return "m"; } }
        function fm(): string { const c = new C(); const e: any = c; const x: any = e.x; e.x = 6; return c.tag`q` + String(x) + "," + String(c.log); }
        export function run(): string { return fa() + " " + fm(); }
        """;

    // Neither declaration of `C` has accessors of its own, so no mark changes: only the row that
    // tied the name to `B1` has to leave the unchanged module.
    [Fact]
    public async Task ReloadThatDropsALineageRowReplacesTheUnchangedModuleThatHadIt()
    {
        await using var project = await Reloadable.StartAsync(("base", TwoBases), ("a", OnlyInherits), ("app", Alone));
        Assert.Equal("a100,B1:5", await project.RunAsync());

        Assert.True(await project.ReloadAsync("app", OtherBase));
        Assert.Empty(project.Errors);
        var fresh = await RunAsync(("base.ts", TwoBases), ("a.ts", OnlyInherits), ("app.ts", OtherBase));
        Assert.Equal("aundefined,undefined mundefined,undefined", fresh);
        Assert.Equal(fresh, await project.RunAsync());

        Assert.True(await project.ReloadAsync("app", Alone));
        Assert.Empty(project.Errors);
        Assert.Equal("a100,B1:5", await project.RunAsync());
    }

    private sealed class Reloadable : IAsyncDisposable
    {
        private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("ts-rt87-");
        private TypeSharpRuntime _runtime = null!;
        public List<string> Errors { get; } = new();

        public static async Task<Reloadable> StartAsync(params (string Name, string Source)[] files)
        {
            var project = new Reloadable();
            foreach (var (name, source) in files)
                project.Write(name, source);
            project._runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(project._dir.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            project._runtime.ReloadError += (_, e) => project.Errors.Add(e.ModuleName);
            return project;
        }

        public void Write(string name, string source) => File.WriteAllText(PathOf(name), source);

        public Task<bool> ReloadAsync(string name, string source)
        {
            Write(name, source);
            return _runtime.ReloadAsync(PathOf(name));
        }

        public async Task<string> RunAsync() => await _runtime.InvokeAsync<string>("app", "run");

        private string PathOf(string name) => Path.Combine(_dir.FullName, name + ".ts");

        public async ValueTask DisposeAsync()
        {
            await _runtime.DisposeAsync();
            _dir.Delete(recursive: true);
        }
    }
}
