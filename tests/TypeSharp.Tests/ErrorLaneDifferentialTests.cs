using TypeSharp.Hosting.Compilation;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-12 differential: a program the GC-14 (declared-class instanceof) or GC-15 (private-key Error
// subclass) lane accepts must give the same answer when the same source is compiled through the
// general path (ordinary classes over the builtin Error family, InstanceOfClass by lineage).
public sealed class ErrorLaneDifferentialTests
{
    private const string Gc15 = "\u0001TSNET.GC15/";

    private static BytecodeModule Compile(string source, bool general)
    {
        var dir = Directory.CreateTempSubdirectory("ts-lane-diff-");
        try
        {
            string path = Path.Combine(dir.FullName, "entry.ts");
            File.WriteAllText(path, source);
            var compiler = new TypeScriptCompilation(dir.FullName) { DisableErrorLane = general };
            compiler.AddSourceFile(path);
            var output = compiler.Compile();
            Assert.Empty(compiler.Diagnostics.GetErrors());
            return Assert.Single(output).Value.Bytecode;
        }
        finally { dir.Delete(recursive: true); }
    }

    private static string Run(BytecodeModule image)
    {
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        foreach (var name in image.FunctionIndex.Keys.Where(n => n.StartsWith("$module_init_", StringComparison.Ordinal)))
            vm.Execute(image, name, context: context);
        return vm.Execute(image, "main", context: context)?.ToString() ?? "undefined";
    }

    private static void SameAnswer(string source, string expected, bool lanesUsed = true)
    {
        var lane = Compile(source, general: false);
        var general = Compile(source, general: true);
        if (lanesUsed)
        {
            Assert.True(lane.DeclaredClasses != null || lane.Functions.Any(f => f.Name.StartsWith(Gc15, StringComparison.Ordinal)),
                "the default compile is expected to use a lane for this program");
            Assert.Null(general.DeclaredClasses);
            Assert.DoesNotContain(general.Functions, f => f.Name.StartsWith(Gc15, StringComparison.Ordinal));
        }
        Assert.Equal(expected, Run(lane));
        Assert.Equal(expected, Run(general));
    }

    [Fact]
    public void Gc15ErrorSubclassMessageThrowCatchAndIdentity()
    {
        SameAnswer("""
            class Notice extends Error { constructor() { super("mensaje"); } }
            export function main(): string {
                const notice = new Notice();
                if (notice.message !== "mensaje") return "missing message";
                try { throw notice; }
                catch (caught) { const result: any = caught; return result === notice ? result.message : "identity lost"; }
            }
            """, "mensaje");
    }

    [Fact]
    public void Gc15SuperMessagePrecedesInstanceInitializersAndBody()
    {
        SameAnswer("""
            let order: string = "";
            function mark(s: string): string { order = order + s; return s; }
            function makeText(): string { mark("caller/"); return "text"; }
            function fail(): string { mark("failed/"); throw "argument"; }
            class Notice extends Error {
                first: string = mark(this.message + "/");
                second: string = mark("second/");
                constructor(text: string) { super((text)); mark("body/"); }
            }
            export function main(): string {
                try { new Notice(fail()); } catch (caught) { mark("caught/"); }
                new Notice(makeText());
                return order;
            }
            """, "failed/caught/caller/text/second/body/");
    }

    [Fact]
    public void Gc15ClassIsAnErrorAndAnInstanceOfItselfButNotOfOthers()
    {
        SameAnswer("""
            class Notice extends Error { constructor() { super("a"); } }
            class Other extends Error { constructor() { super("b"); } }
            export function main(): string {
                const n: any = new Notice();
                return String(n instanceof Notice) + "," + String(n instanceof Other) + "," + String(n instanceof Error) + "," + String(n instanceof TypeError);
            }
            """, "true,false,true,false");
    }

    [Fact]
    public void Gc15NameStackAndStringConversionAgree()
    {
        SameAnswer("""
            class Notice extends Error { constructor() { super("hola"); } }
            export function main(): string {
                const n: any = new Notice();
                return n.name + "|" + n.message + "|" + String(n) + "|" + Object.keys(n).join(",") + "|" + JSON.stringify(n);
            }
            """, "Error|hola|Error: hola||{}");
    }

    [Fact]
    public void Gc14DeclaredClassInstanceofAgreesWithTheLineageTest()
    {
        SameAnswer("""
            class Meter { read(): number { return 4; } }
            class Gauge { read(): number { return 4; } }
            export function main(): string {
                const meter = new Meter();
                return String(meter instanceof Gauge) + "," + String(new Gauge() instanceof Gauge) + "," + String(meter instanceof Meter);
            }
            """, "false,true,true");
    }

    [Fact]
    public void Gc14EvaluatesTheAllocationOnceAndInOrder()
    {
        SameAnswer("""
            let order: number = 0;
            function note(n: number): number { order = order * 10 + n; return n; }
            class Explicit { constructor(a: number, b: number) { note(3); } }
            class Fields { reading: number = note(4); }
            class Helper { read(): number { return 5; } }
            export function main(): boolean {
                const yes = (new Explicit(note(1), note(2)) instanceof Explicit) && (new Fields() instanceof Fields);
                return yes && order === 1234 && new Helper().read() === 5;
            }
            """, "True");
    }

    [Fact]
    public void Gc14ShadowedSlotsAndEmptyClasses()
    {
        SameAnswer("""
            class Rack {}
            class Slot {}
            export function main(): string {
                const item = new Rack();
                { const different = new Slot(); }
                switch (2) {
                    case 1: return "no";
                    case 2: return String(item instanceof Rack) + "," + String(new Slot() instanceof Rack);
                }
                return "no";
            }
            """, "true,false");
    }

    [Fact]
    public void ProgramsOutsideBothLanesAreNotAffectedByTheKnob()
    {
        // Not eligible for any lane: both compiles already take the general path.
        SameAnswer("""
            class Base { v = 1; }
            class Sub extends Base {}
            export function main(): string {
                const s: Base = new Sub();
                const x: any = s;
                return String(s instanceof Sub) + "," + String(x instanceof Base) + "," + String(new Base() instanceof Sub);
            }
            """, "true,true,false", lanesUsed: false);
    }
}
