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

public sealed class ArraySearchFromIndexLinkTests
{
    [Fact]
    public void LinkedAndRestoredNativeCallsKeepTheirOperandsAndUseRemappedNominalHooks()
    {
        // These are independent source modules. A duplicate nominal name forces
        // relocation of both constructors and the verifier-backed valueOf targets.
        var left = Compile("""
            class Offset { valueOf(): number { return 1; } }
            class Other { indexOf(n: any, p: any): string { return "ordinary:" + n + ":" + typeof p; } }
            function left(): string {
                const a = [7,8,7];
                const p = new Offset();
                const o = new Other();
                return String(a.includes(7, p)) + "|" + String(a.indexOf(7, p)) + "|"
                    + String(a.lastIndexOf(7, p)) + "|" + o.indexOf(7,p);
            }
            """);
        var right = Compile("""
            class Offset { valueOf(): number { return 2; } }
            function right(): string {
                const a: any = [7,8,7];
                const p = new Offset();
                return String(a.includes(7, p)) + "|" + String(a.indexOf(7, p)) + "|" + String(a.lastIndexOf(7, p));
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
        Assert.Equal(new[] {
            (Opcodes.Call, "Array::includes", 3), (Opcodes.Call, "Array::indexOf", 3),
            (Opcodes.Call, "Array::lastIndexOf", 3), (Opcodes.Call, "Other::indexOf", 3),
        }, SearchOperands(restored, "left"));
        Assert.Equal(new[] {
            (Opcodes.CallVirt, "includes", 3), (Opcodes.CallVirt, "indexOf", 3), (Opcodes.CallVirt, "lastIndexOf", 3),
        }, SearchOperands(restored, "right"));

        var interpreter = new Interpreter();
        Assert.Equal("true|2|0|ordinary:7:object", Assert.IsType<TsStringValue>(interpreter.Execute(restored, "left")).Value);
        Assert.Equal("true|2|2", Assert.IsType<TsStringValue>(interpreter.Execute(restored, "right")).Value);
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

    private static List<(byte Opcode, string Selector, int Argc)> SearchOperands(BytecodeModule image, string entry)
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
            if (target is "includes" or "indexOf" or "lastIndexOf" or "Array::includes" or "Array::indexOf"
                or "Array::lastIndexOf" or "Other::indexOf")
                calls.Add((opcode, target, BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(ip + 5))));
        }
        return calls;
    }
}
