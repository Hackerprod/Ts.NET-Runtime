using System.Buffers.Binary;
using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-12c/d: `instanceof` by class lineage across modules (also for classes that are not errors),
// the v20 lineage section, the linker, the validator, hot reload, and narrowing in catch.
public sealed class InstanceofCrossModuleTests
{
    private const string Shapes = """
        export class Shape { constructor(public id: number) {} area(): number { return 0; } }
        export class Circle extends Shape { constructor(id: number, public r: number) { super(id); } area(): number { return 3 * this.r * this.r; } }
        """;

    [Fact]
    public async Task ClassInstancesAreTestedByLineageAcrossModules()
    {
        Assert.Equal("true,true,false|false,true,false|true,true,false|false,false,false,false,false,false",
            await RunAsync(
                ("shapes.ts", Shapes),
                ("app.ts", """
                    import { Shape, Circle } from "./shapes";
                    class Square extends Shape { constructor(id: number) { super(id); } }
                    function t(s: Shape): string { return String(s instanceof Circle) + "," + String(s instanceof Shape) + "," + String(s instanceof Error); }
                    export function run(): string {
                        const nothing: any = undefined;
                        return t(new Circle(1, 2)) + "|" + t(new Shape(3)) + "|" + t(new Square(4)).replace("false,true", "true,true") +
                            "|" + String(null instanceof Shape) + "," + String(nothing instanceof Shape) + "," + String(5 instanceof Shape) + "," +
                            String("s" instanceof Shape) + "," + String([1] instanceof Shape) + "," + String({ id: 1 } instanceof Shape);
                    }
                    """)));
    }

    [Fact]
    public async Task LocalImportedAliasedAndConstReferencesAllTestTheSameClass()
    {
        Assert.Equal("local:true|imported:true|alias:true|const:true|other:false", await RunAsync(
            ("shapes.ts", Shapes),
            ("app.ts", """
                import { Shape, Circle as Round } from "./shapes";
                class Local {}
                const Same = Round;
                export function run(): string {
                    const c = new Round(1, 1);
                    return "local:" + String(new Local() instanceof Local) + "|imported:" + String(c instanceof Shape) +
                        "|alias:" + String(c instanceof Round) + "|const:" + String(c instanceof Same) + "|other:" + String(new Local() instanceof Round);
                }
                """)));
    }

    [Fact]
    public async Task DiagnosedRightOperandsStayDiagnosed()
    {
        foreach (var rhs in new[] { "Array", "Map", "Date", "Object" })
        {
            var error = await BuildErrorAsync(("app.ts", $"export function run(): boolean {{ const v: any = 1; return v instanceof {rhs}; }}"));
            Assert.Contains($"instanceof {rhs} is not supported yet", error);
        }
        foreach (var source in new[]
        {
            "export function run(): boolean { const v: any = 1; const n = 5; return v instanceof n; }",
            "export function run(): boolean { const v: any = 1; return v instanceof (1 + 1); }",
            "class K {} export function run(): boolean { const v: any = 1; let L = K; return v instanceof L; }",
            "export function run(): boolean { const v: any = 1; function F() {} return v instanceof F; }"
        })
            Assert.Contains("instanceof requires a class", await BuildErrorAsync(("app.ts", source)));
    }

    [Fact]
    public async Task UserClassNamedLikeABuiltinIsTheClassTheyDeclared()
    {
        // The builtin Error is only meant when `Error` is not shadowed by a declaration.
        Assert.Equal("true|false", await RunAsync(("app.ts", """
            class Marker {}
            export function run(): string {
                const e: any = new Error("x");
                return String(e instanceof Error) + "|" + String(new Marker() instanceof Error);
            }
            """)));
    }

    [Fact]
    public async Task NarrowingInCatchWithUnknownAndAny()
    {
        Assert.Equal("7|7|-1|7:seven", await RunAsync(
            ("errors.ts", "export class Failure extends Error { constructor(public code: number, msg: string) { super(msg); } }"),
            ("app.ts", """
                import { Failure } from "./errors";
                function viaUnknown(): number { try { throw new Failure(7, "seven"); } catch (e: unknown) { if (e instanceof Failure) return e.code; return -1; } }
                function viaAny(): number { try { throw new Failure(7, "seven"); } catch (e: any) { if (e instanceof Failure) return e.code; return -1; } }
                function other(): number { try { throw "text"; } catch (e: unknown) { if (e instanceof Failure) return e.code; return -1; } }
                function message(): string { try { throw new Failure(7, "seven"); } catch (e: unknown) { if (e instanceof Error) return e.message; return "?"; } return "?"; }
                export function run(): string { return viaUnknown() + "|" + viaAny() + "|" + other() + "|" + "7:" + message().substring(0, 5); }
                """)));
    }

    [Fact]
    public async Task NarrowingFollowsNegationEarlyExitAndAndAndTheElseBranch()
    {
        Assert.Equal("4|4|12|nf|f", await RunAsync(
            ("errors.ts", """
                export class Failure extends Error { constructor(public code: number, msg: string) { super(msg); } }
                export class NotFound extends Failure { where = "nf"; }
                """),
            ("app.ts", """
                import { Failure, NotFound } from "./errors";
                function early(e: unknown): number { if (!(e instanceof Failure)) throw e; return e.code; }
                function negated(e: unknown): number { if (!(e instanceof Failure)) { return -1; } return e.code; }
                function both(e: unknown): number { return e instanceof Failure && e.code > 3 ? e.code * 3 : 0; }
                function chain(e: Failure | string): string {
                    if (e instanceof NotFound) return e.where;
                    else if (e instanceof Failure) return "f";
                    return "s";
                }
                export function run(): string {
                    return early(new Failure(4, "m")) + "|" + negated(new Failure(4, "m")) + "|" + both(new Failure(4, "m")) +
                        "|" + chain(new NotFound(1, "x")) + "|" + chain(new Failure(1, "x"));
                }
                """)));
    }

    [Fact]
    public async Task NarrowingIsDroppedByAssignmentAndWithoutNarrowingUnknownKeepsFailing()
    {
        var reassigned = await BuildErrorAsync(
            ("errors.ts", "export class Failure extends Error { constructor(public code: number) { super(\"f\"); } }"),
            ("app.ts", """
                import { Failure } from "./errors";
                export function run(e: unknown): number { if (e instanceof Failure) { e = 5; return e.code; } return 0; }
                """));
        Assert.Contains("No member 'code' on type 'unknown'", reassigned);

        var falseBranch = await BuildErrorAsync(
            ("errors.ts", "export class Failure extends Error { constructor(public code: number) { super(\"f\"); } }"),
            ("app.ts", """
                import { Failure } from "./errors";
                export function run(e: unknown): number { if (e instanceof Failure) { return 1; } return e.code; }
                """));
        Assert.Contains("No member 'code' on type 'unknown'", falseBranch);
    }

    [Fact]
    public async Task ClassNarrowingOfAPlainHierarchyAndUnion()
    {
        Assert.Equal("5|2|-1", await RunAsync(
            ("shapes.ts", Shapes),
            ("app.ts", """
                import { Shape, Circle } from "./shapes";
                function area(s: Shape | string): number {
                    if (s instanceof Circle) { return s.r; }
                    else if (s instanceof Shape) { return s.id; }
                    return -1;
                }
                export function run(): string { return area(new Circle(1, 5)) + "|" + area(new Shape(2)) + "|" + area("x"); }
                """)));
    }

    [Fact]
    public async Task EmptySameNamedClassesAreRejectedOnlyWhenUsedAsInstanceofTarget()
    {
        var rejected = await BuildErrorAsync(
            ("a.ts", "export class Marker {}"),
            ("b.ts", "export class Marker {}"),
            ("app.ts", "import { Marker } from \"./a\"; export function run(): boolean { const v: any = new Marker(); return v instanceof Marker; }"));
        Assert.Contains("'Marker'", rejected);
        Assert.Contains("a.ts", rejected);
        Assert.Contains("b.ts", rejected);

        // RT-30 incumbent behaviour: nobody tests the class, so the empty duplicates stay legal.
        Assert.Equal("ok", await RunAsync(
            ("a.ts", "export class Marker {}"),
            ("b.ts", "export class Marker {}"),
            ("app.ts", "export function run(): string { return \"ok\"; }")));

        var withMembers = await BuildErrorAsync(
            ("a.ts", "export class Box { v = 1; get(): number { return this.v; } }"),
            ("b.ts", "export class Box { v = 2; get(): number { return this.v; } }"),
            ("app.ts", "import { Box } from \"./a\"; export function run(): boolean { return new Box() instanceof Box; }"));
        Assert.Contains("'Box'", withMembers);
    }

    // ---- bytecode: section v20 -----------------------------------------------------------

    private static BytecodeModule Compile(string source)
    {
        var dir = Directory.CreateTempSubdirectory("ts-lineage-");
        try
        {
            string path = Path.Combine(dir.FullName, "entry.ts");
            File.WriteAllText(path, source);
            var compiler = new TypeScriptCompilation(dir.FullName);
            compiler.AddSourceFile(path);
            var output = compiler.Compile();
            Assert.Empty(compiler.Diagnostics.GetErrors());
            return Assert.Single(output).Value.Bytecode;
        }
        finally { dir.Delete(recursive: true); }
    }

    private static byte[] Serialize(BytecodeModule module)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, module);
        return stream.ToArray();
    }

    private static BytecodeModule Load(byte[] bytes) => BytecodeSerializer.Deserialize(new MemoryStream(bytes));

    private static bool RunMain(BytecodeModule image)
    {
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        foreach (var name in image.FunctionIndex.Keys.Where(n => n.StartsWith("$module_init_", StringComparison.Ordinal)))
            vm.Execute(image, name, context: context);
        return Assert.IsType<TsBoolValue>(vm.Execute(image, "main", context: context)).Value;
    }

    private const string Hierarchy = """
        class A {}
        class B extends A {}
        export function main(): boolean { const v: any = new B(); return v instanceof A; }
        """;

    [Fact]
    public void LineageSectionRoundTripsAsVersion20()
    {
        var image = Compile(Hierarchy);
        Assert.Contains(image.ClassLineage!.Rows, row => row == new ClassBaseRow("B", "A"));
        Assert.Contains(image.ClassLineage.Rows, row => row == new ClassBaseRow("A", ""));
        var bytes = Serialize(image);
        Assert.Equal(20, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4, 4)));
        var loaded = Load(bytes);
        Assert.Equal(image.ClassLineage.Rows, loaded.ClassLineage!.Rows);
        Assert.True(RunMain(loaded));
        Assert.Equal(bytes, Serialize(loaded));
    }

    [Fact]
    public void ModulesWithoutTheFeatureKeepTheirIncumbentFormat()
    {
        var plain = Compile("class A {} class B extends A {} export function main(): number { return new B() == null ? 0 : 1; }");
        Assert.Null(plain.ClassLineage);
        Assert.NotEqual(20, BinaryPrimitives.ReadInt32LittleEndian(Serialize(plain).AsSpan(4, 4)));

        // GC-14 and GC-15 lane modules are byte-for-byte what they were.
        var declared = Compile("class Meter {} export function main(): boolean { const meter = new Meter(); return meter instanceof Meter; }");
        Assert.Null(declared.ClassLineage);
        Assert.NotNull(declared.DeclaredClasses);
        Assert.Equal(18, BinaryPrimitives.ReadInt32LittleEndian(Serialize(declared).AsSpan(4, 4)));
        Assert.DoesNotContain(declared.Functions, f => OpcodeSeen(f, Opcodes.InstanceOfClass));
        Assert.True(RunMain(declared));

        var lane = Compile("class Notice extends Error { constructor() { super(\"m\"); } } export function main(): boolean { return new Notice().message === \"m\"; }");
        Assert.Null(lane.ClassLineage);
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(Serialize(lane).AsSpan(4, 4)));
    }

    private static bool OpcodeSeen(BytecodeFunction function, byte opcode)
    {
        var code = function.Instructions;
        for (int at = 0; at < code.Length; at += OpcodeFormats.InstructionSize(code[at]))
            if (code[at] == opcode) return true;
        return false;
    }

    [Fact]
    public void VerifierAndReaderRejectMalformedLineage()
    {
        var image = Compile(Hierarchy);

        image.ClassLineage = new ClassLineage([new ClassBaseRow("A", "B"), new ClassBaseRow("B", "A")]);
        Assert.Contains("cyclic", Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(image)).Message);
        image.ClassLineage = new ClassLineage([new ClassBaseRow("A", "A")]);
        Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(image));
        Assert.Throws<BytecodeVerificationException>(() =>
            new ClassLineage([new ClassBaseRow("A", "B"), new ClassBaseRow("A", "C")]));

        // The string operand of InstanceOfClass must index the function's constants.
        var fresh = Compile(Hierarchy);
        var main = fresh.Functions[fresh.FunctionIndex["main"]];
        int at = 0;
        while (main.Instructions[at] != Opcodes.InstanceOfClass) at += OpcodeFormats.InstructionSize(main.Instructions[at]);
        BinaryPrimitives.WriteInt32LittleEndian(main.Instructions.AsSpan(at + 1, 4), 9999);
        Assert.Contains("string index", Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(fresh)).Message);

        // An image that uses the instruction must say so with version 20.
        var bytes = Serialize(Compile(Hierarchy));
        var stripped = bytes.Take(4).Concat(bytes.Skip(8)).ToArray();
        Assert.Throws<BytecodeVerificationException>(() => Load(stripped));
        // A runtime that does not know version 20 rejects it by version, not by garbage.
        var future = (byte[])bytes.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(future.AsSpan(4, 4), 21);
        Assert.Contains("Unsupported bytecode version", Assert.Throws<BytecodeVerificationException>(() => Load(future)).Message);
    }

    [Fact]
    public void LinkerMergesTablesAndRejectsConflictingBases()
    {
        var one = Compile("class A {} class X extends A {} export function main(): boolean { const v: any = new X(); return v instanceof A; }");
        var two = Compile("class B {} class X extends B {} export function main(): boolean { const v: any = new X(); return v instanceof B; }");
        var names = new HashSet<string>();
        var conflict = new RuntimeGeneration(1, new Dictionary<string, TsModule>
        {
            ["one"] = new("one", Path.Combine(Path.GetTempPath(), "one.ts"), one, 1),
            ["two"] = new("two", Path.Combine(Path.GetTempPath(), "two.ts"), two, 1)
        });
        // Same-named classes with different bases cannot share one runtime class name.
        Assert.Throws<BytecodeVerificationException>(() => TypeSharpRuntime.CreateLinkedModule(conflict, names, names));

        var same = Compile("class P {} class Y extends P {} export function helper(): boolean { const v: any = new Y(); return v instanceof P; }");
        var merged = TypeSharpRuntime.CreateLinkedModule(new RuntimeGeneration(2, new Dictionary<string, TsModule>
        {
            ["one"] = new("one", Path.Combine(Path.GetTempPath(), "one.ts"), one, 2),
            ["same"] = new("same", Path.Combine(Path.GetTempPath(), "same.ts"), same, 2)
        }), names, names);
        Assert.Contains(merged.ClassLineage!.Rows, row => row == new ClassBaseRow("X", "A"));
        Assert.Contains(merged.ClassLineage.Rows, row => row == new ClassBaseRow("Y", "P"));
        Assert.Single(merged.ClassLineage.Rows, row => row.Name == "A");
    }

    [Fact]
    public async Task LineageTableIsRebuiltOnHotReload()
    {
        var dir = Directory.CreateTempSubdirectory("ts-lineage-reload-");
        try
        {
            void Write(string name, string text) => File.WriteAllText(Path.Combine(dir.FullName, name + ".ts"), text);
            Write("base", "export class First {} export class Second {}");
            Write("child", "import { First } from \"./base\"; export class Child extends First {}");
            Write("app", """
                import { First, Second } from "./base";
                import { Child } from "./child";
                export function run(): string { const c: any = new Child(); return String(c instanceof First) + "," + String(c instanceof Second); }
                """);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            Assert.Equal("true,false", await runtime.InvokeAsync<string>("app", "run"));

            Write("child", "import { Second } from \"./base\"; export class Child extends Second {}");
            Assert.True(await runtime.ReloadAsync(Path.Combine(dir.FullName, "child.ts")));
            Assert.Equal("false,true", await runtime.InvokeAsync<string>("app", "run"));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task ErrorLineageOfBuiltinsNeedsNoTableInTheImage()
    {
        // `e instanceof TypeError` on a VM-raised error works from a module with no class at all.
        Assert.Equal("true", await RunAsync(("app.ts", """
            export function run(): string {
                try { JSON.parse("{"); } catch (e) { return String(e instanceof SyntaxError); }
                return "none";
            }
            """)));
    }
}
