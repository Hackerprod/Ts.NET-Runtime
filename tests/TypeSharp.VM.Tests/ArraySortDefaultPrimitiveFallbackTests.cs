using TypeSharp.IR;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.VM.Tests;

public sealed class ArraySortDefaultPrimitiveFallbackTests
{
    [Fact]
    public void OmittedComparator_LateOrdinaryObjectKeepsWholeReceiverOnLegacyPath()
    {
        const string source = """
            function main(values: any[]): any[] { return values.sort(); }
            """;
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(source).Tokenize());
        var binder = new TypeSharp.Semantics.Binder.Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);

        var ir = new IRGenerator().Generate(bound);
        var entry = Assert.Single(ir.Functions, function => function.Name == "main");
        var call = Assert.Single(entry.Blocks.SelectMany(b => b.Instructions), i => i.Opcode == Opcode.Call);
        Assert.Equal("Array::sort", Assert.IsType<string>(call.OperandObject));
        Assert.Equal(1, call.Operand1);

        var two = new TsInt32Value(2);
        var three = new TsStringValue("3");
        var ten = new TsInt32Value(10);
        var one = new TsInt32Value(1);
        var marker = new TsObjectValue(new TsObject("Object"));
        var markerField = new TsInt32Value(7);
        marker.Value.SetField("x", markerField);
        var backing = new TsArray();
        foreach (var value in new TsValue[] { two, three, ten, one, marker })
            backing.Add(value);
        var receiver = new TsArrayValue(backing);

        var vm = new TypeSharp.VM.Interpreter.Interpreter();
        var result = vm.Execute(BytecodeCompiler.Compile(ir), "main", [receiver]);

        Assert.Same(receiver, result);
        Assert.Same(backing, receiver.Value);
        Assert.Same(markerField, marker.Value.GetField("x"));
        TsValue[] expected = [three, marker, one, two, ten];
        Assert.Equal(expected.Length, backing.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.False(backing.IsHole(i));
            Assert.Same(expected[i], backing.Get(i));
        }
    }
}
