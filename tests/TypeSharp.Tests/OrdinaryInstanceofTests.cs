using System.Buffers.Binary;
using TypeSharp.Hosting.Compilation;
using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class OrdinaryInstanceofTests
{
    [Fact]
    public void MatchesItsOwnDeclaredConstructor()
    {
        var image = Compile("""
            class Meter {}
            export function main(): boolean {
                const meter = new Meter();
                return meter instanceof Meter;
            }
            """).Image;
        Assert.True(Assert.IsType<TsBoolValue>(new Interpreter().Execute(image, "main")).Value);
        const string explicitSource = """
            class Gauge {
                reading: number;
                constructor(n: number) { this.reading = n; }
            }
            export function main(): boolean {
                return new Gauge(19) instanceof Gauge;
            }
            """;
        Assert.True(Assert.IsType<TsBoolValue>(new Interpreter().Execute(Compile(explicitSource).Image, "main")).Value);
        Assert.True(Assert.IsType<TsBoolValue>(new Interpreter().Execute(Compile(";\n" + explicitSource).Image, "main")).Value);

        var slots = Compile("""
            class Rack {}
            class Slot {}
            export function main(): boolean {
                const item = new Rack();
                { const different = new Slot(); }
                switch (2) {
                    case 1: return false;
                    case 2: return item instanceof Rack && second() && direct();
                }
                return false;
            }
            function second(): boolean {
                const item = new Slot();
                return item instanceof Slot;
            }
            function direct(): boolean {
                const unrelated = new Slot();
                { const unrelated = new Slot(); }
                return new Rack() instanceof Rack;
            }
            """).Image;
        Assert.True(Assert.IsType<TsBoolValue>(new Interpreter().Execute(slots, "main")).Value);
    }

    [Fact]
    public void DistinguishesDifferentDeclaredConstructorsWithSameShape()
    {
        var (ir, original) = Compile("""
            class Meter { read(): number { return 4; } }
            class Gauge { read(): number { return 4; } }
            export function main(): boolean {
                const meter = new Meter();
                return meter instanceof Gauge;
            }
            export function own(): boolean { return new Gauge() instanceof Gauge; }
            """);
        Assert.Equal(new[] { "Meter", "Gauge" }, ir.DeclaredClasses.Select(r => r.DisplayName));
        Assert.All(ir.DeclaredClasses, r => Assert.Null(r.Constructor));
        var mainIr = ir.Functions.Single(f => f.Name == "main").Blocks.SelectMany(b => b.Instructions).ToArray();
        Assert.Equal(0, Assert.Single(mainIr, i => i.Opcode == DeclaredClassIROpcodes.New).Operand0);
        Assert.Equal(1, Assert.Single(mainIr, i => i.Opcode == DeclaredClassIROpcodes.Test).Operand0);
        Assert.DoesNotContain(original.Functions, f => f.Name.EndsWith("::.ctor", StringComparison.Ordinal));
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, original);
        stream.Position = 0;
        var image = BytecodeSerializer.Deserialize(stream);
        var rows = image.DeclaredClasses!;
        Assert.Equal(new[] { "Meter", "Gauge" }, rows.Select(r => r.DisplayName));
        Assert.All(rows, row =>
        {
            Assert.Equal(-1, row.CtorOrdinal);
            Assert.Equal(0, row.Start);
            Assert.Equal(image.Functions.Length, row.Count);
        });
        Assert.NotSame(rows[0].Identity, rows[1].Identity);
        Assert.Equal((0, 0), Assert.Single(Ops(image, "main"), op => op.Opcode == Opcodes.NewDeclaredClass).Operands);
        Assert.Equal((1, 0), Assert.Single(Ops(image, "main"), op => op.Opcode == Opcodes.InstanceOfDeclaredClass).Operands);
        Assert.False(Assert.IsType<TsBoolValue>(new Interpreter().Execute(image, "main")).Value);
        Assert.True(Assert.IsType<TsBoolValue>(new Interpreter().Execute(image, "own")).Value);
    }

    [Fact]
    public void EvaluatesAllocationOnceAndPreservesOrdinaryDispatch()
    {
        const string mixed = """
            class Empty {}
            export function feature(): boolean { const a = new Empty(); return a instanceof Empty; }
            export function control(): boolean { const a = new Empty(); return true; }
            """;
        var image = Compile(mixed).Image;
        Assert.DoesNotContain(image.Functions, f => f.Name.EndsWith("::.ctor", StringComparison.Ordinal));
        Assert.Single(Ops(image, "feature"), op => op.Opcode == Opcodes.NewDeclaredClass);
        Assert.Single(Ops(image, "control"), op => op.Opcode == Opcodes.NewObject);
        var limit = new VMRuntimeLimits { MaximumRecursionDepth = 1 };
        var measured = new Interpreter(limit);
        using var context = measured.CreateContext();
        var (feature, featureHeap) = Measure("feature");
        var (legacy, legacyHeap) = Measure("control");
        Assert.Equal(legacy + 1, feature); // replaces constant load with local load plus one predicate
        Assert.Equal(legacyHeap + 2 * IntPtr.Size, featureHeap);

        (long, long) Measure(string function)
        {
            long start = context.InstructionCount, heap = context.Heap.LogicalBytes;
            Assert.True(Assert.IsType<TsBoolValue>(measured.Execute(image, function, context: context)).Value);
            return (context.InstructionCount - start, context.Heap.LogicalBytes - heap);
        }

        var (ir, bodies) = Compile("""
            let order: number = 0;
            function note(n: number): number { order = order * 10 + n; return n; }
            class Explicit {
                constructor(a: number, b: number) { note(3); }
            }
            class Fields { reading: number = note(4); }
            class Helper { read(): number { return 5; } }
            export function main(): boolean {
                const yes = (new Explicit(note(1), note(2)) instanceof Explicit)
                    && (new Fields() instanceof Fields);
                return yes && order === 1234 && new Helper().read() === 5;
            }
            """);
        Assert.All(ir.DeclaredClasses, row => Assert.Same(
            ir.Functions.Single(f => f.Name == row.DisplayName + "::.ctor"), row.Constructor));
        Assert.All(bodies.DeclaredClasses!, row => Assert.Equal(row.DisplayName + "::.ctor", bodies.Functions[row.CtorOrdinal].Name));
        // Run the ordinary module initializer first, then execute both real bodies.
        var vm = new Interpreter();
        using var fresh = vm.CreateContext();
        foreach (var init in bodies.Functions.Where(f => f.Name.Contains("module_init", StringComparison.Ordinal)))
            vm.Execute(bodies, init.Name, context: fresh);
        Assert.True(Assert.IsType<TsBoolValue>(vm.Execute(bodies, "main", context: fresh)).Value);

        Assert.Equal("74", Run("class Meter { read(): number { return 4; } } class Gauge extends Meter { read(): number { return 7; } } export function main(): number { return new Gauge().read() * 10 + new Meter().read(); }"));
        Assert.Equal("True", Run("class Meter { read(): number { return 4; } } export function main(): boolean { const first = new Meter(); const second = new Meter(); const alias = first; return first === alias && first !== second; }"));
        Assert.Equal("function", Run("const Meter = class Readout { read(): number { return 4; } }; export function main(): string { return typeof Meter; }"));
        var missing = Assert.Throws<InvalidOperationException>(() => Compile("class Meter { read(): number { return 4; } } export function main(): number { return new Meter().notAMeterMethod(); }"));
        Assert.Contains("notAMeterMethod", missing.Message);
        Assert.Equal("43", Run("class Meter { read(): number { return 4; } } class Gauge extends Meter { extra(): number { return 3; } } export function main(): number { const item = new Gauge(); return item.read() * 10 + item.extra(); }"));
        Assert.Equal("44", Run("class Meter { read(): number { return 4; } } class Gauge extends Meter { read(): number { return 7; } } function readMeter(m: Meter): number { return m.read(); } export function main(): number { return readMeter(new Gauge()) * 10 + readMeter(new Meter()); }"));
    }

    [Fact]
    public void RejectsOperandsOutsideOrdinaryDeclaredClassLane()
    {
        const string prefix = "class Meter { read(): number { return 4; } } ";
        foreach (string source in new[]
        {
            prefix + "class Gauge extends Meter { read(): number { return 7; } } export function main(): boolean { return new Gauge() instanceof Meter; }",
            "class Meter {} class Gauge extends Meter {} export function main(): boolean { return new Meter() instanceof Gauge; }",
            prefix + "export function main(): boolean { return { read: 4 } instanceof Meter; }",
            prefix + "export function main(): boolean { return 1 instanceof Meter; }",
            prefix + "export function main(): boolean { const Alias = Meter; return new Meter() instanceof Alias; }",
            prefix + "export function main(): boolean { const Other = class {}; return new Meter() instanceof Other; }",
            prefix + "export function main(): boolean { const Meter = 1; return new Meter() instanceof Meter; }",
            prefix + "export function main(): boolean { return new Meter() instanceof Object; }",
            prefix + "class Gauge extends Meter {} export function main(): boolean { return new Gauge() instanceof Gauge; }",
            prefix + "export function main(): boolean { let value = new Meter(); return value instanceof Meter; }",
            prefix + "export function main(): boolean { const value: Meter = new Meter(); return value instanceof Meter; }",
            prefix + "export function main(): boolean { const alias = new Meter(); const value = alias; return value instanceof Meter; }",
            prefix + "export function main(): boolean { const value = new Meter(); [value] = [new Meter()]; return value instanceof Meter; }",
            "class Meter {} function early(): boolean { return new Meter() instanceof Meter; } early();",
            "class Meter {} export function outer(): boolean { function inner(): boolean { return new Meter() instanceof Meter; } return inner(); }"
        })
        {
            var error = Assert.Throws<InvalidOperationException>(() => Compile(source));
            Assert.Contains("instanceof ", error.Message);
        }

        CheckBoundary("""
            class Rack {}
            class Slot {}
            export function main(): boolean {
                const item = new Rack();
                {
                    const item = new Slot();
                }
                return item instanceof Rack;
            }
            """, "an unambiguous inferred const local slot");
        CheckBoundary("""
            class Rack {}
            export function main(): boolean {
                const item = new Rack();
                try { throw "note"; } catch (item) {}
                return item instanceof Rack;
            }
            """, "an unambiguous inferred const local slot");
        CheckBoundary("""
            class Rack {}
            export function main(): boolean {
                switch (2) {
                    case 1:
                        const item = new Rack();
                    case 2:
                        return item instanceof Rack;
                }
                return false;
            }
            """, "an inferred const initialized by an earlier direct statement");
        CheckBoundary("""
            class Rack {}
            export function main(result: boolean = new Rack() instanceof Rack): boolean {
                return result;
            }
            """, "a use in an ordinary top-level function body");

        Assert.Equal("19", Run("""
            class Rack { marker: number = 7; }
            class Slot { marker: number = 19; }
            export function main(): number {
                const item = new Rack();
                {
                    const item = new Slot();
                }
                return item.marker;
            }
            """));

        static void CheckBoundary(string source, string expected) =>
            Assert.Contains("instanceof requires " + expected,
                Assert.Throws<InvalidOperationException>(() => Compile(source)).Message);

        var dir = Directory.CreateTempSubdirectory("declared-instanceof-");
        try
        {
            var entry = Path.Combine(dir.FullName, "entry.ts");
            var helper = Path.Combine(dir.FullName, "helper.ts");
            File.WriteAllText(helper, "export class Other { constructor() {} }");
            File.WriteAllText(entry, "import { Other } from './helper'; class Meter {} export function main(): boolean { return new Meter() instanceof Other; }");
            var compilation = new TypeScriptCompilation(dir.FullName);
            compilation.AddSourceFile(helper);
            compilation.AddSourceFile(entry);
            compilation.Compile();
            Assert.Contains(compilation.Diagnostics.All, d => d.Message.Contains("instanceof ", StringComparison.Ordinal));
            Assert.DoesNotContain(compilation.CompiledModules.Keys, k => k == "entry");
        }
        finally { dir.Delete(recursive: true); }
        Assert.Equal("function", Run("const Slot = class Readout {}; export function main(): string { return typeof Slot; }"));
    }

    private static string? Run(string source) => new Interpreter().Execute(Compile(source).Image, "main")?.ToString();

    private static (ModuleIR IR, BytecodeModule Image) Compile(string source)
    {
        var parser = new Parser(new Lexer(source, "instanceof.ts").Tokenize());
        var syntax = parser.Parse("instanceof.ts");
        Assert.Empty(parser.Diagnostics);
        var binder = new Binder();
        var bound = binder.Bind(syntax);
        if (binder.Diagnostics.HasErrors)
            throw new InvalidOperationException(string.Join("\n", binder.Diagnostics.All));
        var ir = new IRGenerator().Generate(bound);
        return (ir, BytecodeCompiler.Compile(ir));
    }

    private static IEnumerable<(byte Opcode, (int, int) Operands)> Ops(BytecodeModule module, string function)
    {
        var code = module.Functions[module.FunctionIndex[function]].Instructions;
        for (int at = 0; at < code.Length; at += OpcodeFormats.InstructionSize(code[at]))
        {
            var op = code[at];
            int Read(int n) => BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(at + n, 4));
            yield return (op, op switch
            {
                Opcodes.NewDeclaredClass => (Read(1), Read(5)),
                Opcodes.InstanceOfDeclaredClass => (Read(1), 0),
                _ => (0, 0)
            });
        }
    }
}
