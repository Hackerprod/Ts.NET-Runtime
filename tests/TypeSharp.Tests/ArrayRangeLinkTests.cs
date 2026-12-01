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

public sealed class ArrayRangeLinkTests
{
    [Fact]
    public void BothLinkedModulesUseTheirOwnNominalHooksBeforeAndAfterSerialization()
    {
        var generation = new RuntimeGeneration(0, new Dictionary<string,TsModule>(StringComparer.Ordinal)
        {
            ["left"] = new TsModule("left","left.ts",Compile("left","any[]","L",1),0),
            ["right"] = new TsModule("right","right.ts",Compile("right","any","R",2),0)
        });
        var reserved = new HashSet<string>(Builtins.Names,StringComparer.Ordinal);
        reserved.UnionWith(Interpreter.HigherOrderIntrinsicNames);
        var linked = TypeSharpRuntime.CreateLinkedModule(generation,reserved,reserved);
        BytecodeVerifier.Verify(linked);
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream,linked);
        stream.Position = 0;
        var restored = BytecodeSerializer.Deserialize(stream);
        BytecodeVerifier.Verify(restored);
        Assert.Equal(stream.Length,stream.Position);

        foreach (var image in new[] {linked,restored})
        {
            foreach (var (side,prefix,opcode) in new[] {("left","Array::",Opcodes.Call),("right","",Opcodes.CallVirt)})
            {
                Assert.Contains($"$module_{side}_Offset::valueOf",image.FunctionIndex.Keys);
                var function = image.Functions[image.FunctionIndex[side]];
                var code = function.Instructions;
                var calls = new List<(byte,string,int)>();
                for (int i = 0; i < code.Length; i += OpcodeFormats.InstructionSize(code[i]))
                {
                    byte op = code[i];
                    if (op is not (Opcodes.Call or Opcodes.CallVirt)) continue;
                    string target = function.StringConstants[BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(i+1))];
                    if (target is "slice" or "splice" or "fill" or "Array::slice" or "Array::splice" or "Array::fill")
                        calls.Add((op,target,BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(i+5))));
                }
                Assert.Equal(new[] {(opcode,prefix+"slice",3),(opcode,prefix+"splice",4),(opcode,prefix+"fill",4)},calls);
            }

            var vm = new Interpreter();
            using var ctx = vm.CreateContext();
            Assert.Equal("8,9|8|7,77,77|LLL",Run("left"));
            Assert.Equal("9|9|7,8,77|RRR",Run("right"));
            string Run(string entry) => Assert.IsType<TsStringValue>(vm.Execute(image,entry,[],ctx)).Value;
        }
    }

    private static BytecodeModule Compile(string name,string type,string trace,int index)
    {
        string source = $$"""
            let trace = "";
            class Offset { valueOf():number { trace += "{{trace}}"; return {{index}}; } }
            function {{name}}():string {
                trace = "";
                const a:{{type}} = [7,8,9];
                const p = new Offset();
                const s = a.slice(p,3);
                const r = a.splice(p,1,88);
                const f = a.fill(77,p,3);
                return (s.join(",") as string) + "|" + (r.join(",") as string) + "|" + (f.join(",") as string) + "|" + trace;
            }
            """;
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(source).Tokenize());
        var binder = new TypeSharp.Semantics.Binder.Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        return BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
    }
}
