using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Vm = TypeSharp.VM.Interpreter.Interpreter;
using Parser = TypeSharp.Syntax.Parser.Parser;

namespace TypeSharp.VM.Tests;

public sealed class StringOperandProvenanceTests
{
    [Fact]
    public void OwnUnsupportedValuesShadowInheritedSlotsWhileAbsentSlotsDoNot()
    {
        var image = Compile("""
            class Parent {
                valueOf(): number { return 1; }
                toString(): string { return "2"; }
            }
            class Child extends Parent { }
            class NotCallable { }
            async function ignored(): number { return 1; }
            function* ignoredGenerator(): any { yield 1; }
            export function main(): any {
                const x: any = new Child();
                const out: any[] = ["ABCD".charAt(x)];
                x.valueOf = ignored; out.push("ABCD".charAt(x));
                x.valueOf = ignoredGenerator; out.push("ABCD".charAt(x));
                x.valueOf = NotCallable; out.push("ABCD".charAt(x));
                x.valueOf = undefined; out.push("ABCD".charAt(x));
                delete x.valueOf; out.push("ABCD".charAt(x));
                return out;
            }
            """);
        var result = Assert.IsType<TsArrayValue>(new Vm().Execute(image, "main"));
        Assert.Equal(new[] { "B", "C", "C", "C", "C", "B" },
            Enumerable.Range(0, result.Value.Count).Select(i => Text(result.Value.Get(i))));
    }

    [Fact]
    public void LiteralAllocationKeepsObjectBrandAndIsNotMarkerTextAccess()
    {
        var image = Compile("""
            export function main(): any {
                const obj = {["<ordinary object literal>"]: 4};
                return [obj, obj["<ordinary object literal>"], "<ordinary object literal>"];
            }
            """);
        var array = Assert.IsType<TsArrayValue>(new Vm().Execute(image, "main"));
        Assert.Equal("Object", Assert.IsType<TsObjectValue>(array.Value.Get(0)).Value.TypeName);
        Assert.Equal("4", array.Value.Get(1).ToString());
        Assert.Equal("<ordinary object literal>", Text(array.Value.Get(2)));
    }

    [Theory]
    [InlineData(Opcodes.Call, 0)]
    [InlineData(Opcodes.CallHost, 0)]
    [InlineData(Opcodes.CallVirt, 0)]
    [InlineData(Opcodes.LoadFunc, -1)]
    [InlineData(Opcodes.MakeClosure, 0)]
    [InlineData(Opcodes.NewObject, 1)]
    public void LiteralOperandIsOnlyAnAllocationSelector(byte opcode, int secondOperand)
    {
        var code = new List<byte> { opcode, 0, 0, 0, 0 };
        if (secondOperand >= 0) code.AddRange([checked((byte)secondOperand), 0, 0, 0]);
        code.Add(Opcodes.Return);
        var fn = new BytecodeFunction("main", code.ToArray(), 0, 0, false,
            ["<ordinary object literal>"], [], []);
        var invalid = new BytecodeModule("structural-only", [fn]);
        // This exercises only verification, never execution of a rejected image.
        var error = Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(invalid));
        Assert.Contains("zero-arity NEW_OBJECT", error.Message);
    }

    private static string Text(TsValue? value) => Assert.IsType<TsStringValue>(value).Value;

    private static BytecodeModule Compile(string source)
    {
        var parser = new Parser(new Lexer(source).Tokenize());
        var binder = new Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var module = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(module);
        return module;
    }
}
