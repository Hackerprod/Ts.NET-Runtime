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
}
