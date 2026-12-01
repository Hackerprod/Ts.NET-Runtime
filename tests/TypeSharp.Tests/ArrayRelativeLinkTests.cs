using System.Buffers.Binary;
using TypeSharp.Hosting;
using TypeSharp.IR;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class ArrayRelativeLinkTests
{
    [Fact]
    public void LinkedAndRestoredNativeCallsKeepTheirOperandsAndUseRemappedNominalHooks()
    {
        // These are independent source modules. A duplicate nominal name forces
        // relocation of both constructors and the verifier-backed valueOf targets.
        var left = Compile("""
            let trace = "";
            class Offset { valueOf(): number { trace += "L"; return 1; } }
            class Array { at(n: any): string { return "ordinary:" + n; } }
            function left(): string {
                trace = "";
                const a = [7,8,9];
                const p = new Offset();
                const Alias = Array;
                const o = new Alias();
                return String(a.at(p)) + "|" + a.copyWithin(0,p).join(",") + "|" + o.at(7) + "|" + trace;
            }
            """);
        var right = Compile("""
            let trace = "";
            class Offset { valueOf(): number { trace += "R"; return 2; } }
            function right(): string {
                trace = "";
                const a: any = [7,8,9];
                const p = new Offset();
                return String(a.at(p)) + "|" + a.copyWithin(0,p,undefined).join(",") + "|" + trace;
            }
            """);
        var generation = new RuntimeGeneration(0, new Dictionary<string, TsModule>(StringComparer.Ordinal)
        {
            ["left"] = new TsModule("left", "left.ts", left, 0),
            ["right"] = new TsModule("right", "right.ts", right, 0),
        });
        var reserved = new HashSet<string>(Builtins.Names, StringComparer.Ordinal);
        reserved.UnionWith(Interpreter.HigherOrderIntrinsicNames);
        var linked = TypeSharpRuntime.CreateLinkedModule(generation, reserved, reserved);
        BytecodeVerifier.Verify(linked);
        Assert.Contains("$module_left_Offset::valueOf", linked.FunctionIndex.Keys);
        Assert.Contains("$module_right_Offset::valueOf", linked.FunctionIndex.Keys);

        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, linked);
        stream.Position = 0;
        var restored = BytecodeSerializer.Deserialize(stream);
        BytecodeVerifier.Verify(restored);
        Assert.Equal(stream.Length, stream.Position);
        foreach (var image in new[] { linked, restored })
        {
            Assert.Equal(new[] {
                (Opcodes.Call, "Array::<relative-at>", 2),
                (Opcodes.Call, "Array::<relative-copyWithin>", 3),
                (Opcodes.Call, "Array::at", 2),
            }, RelativeOperands(image, "left"));
            Assert.Equal(new[] {
                (Opcodes.CallVirt, "at", 2),
                (Opcodes.CallVirt, "copyWithin", 4),
            }, RelativeOperands(image, "right"));
            var interpreter = new Interpreter();
            Assert.Equal("8|8,9,9|ordinary:7|LL", Assert.IsType<TsStringValue>(interpreter.Execute(image, "left")).Value);
            Assert.Equal("9|9,8,9|RR", Assert.IsType<TsStringValue>(interpreter.Execute(image, "right")).Value);
        }
    }

    private static BytecodeModule Compile(string source)
    {
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(source).Tokenize());
        var binder = new TypeSharp.Semantics.Binder.Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        return BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
    }

    private static List<(byte Opcode, string Selector, int Argc)> RelativeOperands(BytecodeModule image, string entry)
    {
        var function = image.Functions[image.FunctionIndex[entry]];
        var code = function.Instructions;
        var calls = new List<(byte, string, int)>();
        for (int ip = 0; ip < code.Length; ip += OpcodeFormats.InstructionSize(code[ip]))
        {
            byte opcode = code[ip];
            if (opcode is not (Opcodes.Call or Opcodes.CallVirt))
                continue;
            string target = function.StringConstants[BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(ip + 1))];
            if (target is "at" or "copyWithin" or "Array::<relative-at>" or "Array::<relative-copyWithin>" or "Array::at")
                calls.Add((opcode, target, BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(ip + 5))));
        }
        return calls;
    }
}
