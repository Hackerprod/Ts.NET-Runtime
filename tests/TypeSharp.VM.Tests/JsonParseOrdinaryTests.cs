using System.Buffers.Binary;
using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

public sealed class JsonParseOrdinaryTests
{
    [Fact]
    public void ParsesOrdinaryDocuments()
    {
        var module = Compile("""
            function main(s: string): any { return JSON.parse(s); }
            function inspect(s: string): any {
                const x = JSON.parse(s);
                return x.name === "Ada" && x.flags[0] === true &&
                    x.flags[1] === null && x.flags[2].score === 2 &&
                    x.flags[2]["quoted key"] === "yes";
            }
            """);
        var vm = new Vm();
        TsValue? Evaluate(string text, string entry = "main") =>
            vm.Execute(module, entry, [TsValue.FromString(text)]);

        Assert.True(Assert.IsType<TsBoolValue>(Evaluate(
            """{"name":"Ada","flags":[true,null,{"score":2,"quoted key":"yes"}]}""", "inspect")).Value);
        Assert.Empty(Assert.IsType<TsObjectValue>(Evaluate("{}")).Value.Fields);
        Assert.Equal(0, Assert.IsType<TsArrayValue>(Evaluate("[]")).Value.Count);
        Assert.False(Assert.IsType<TsBoolValue>(Evaluate("false")).Value);
        Assert.Same(TsValue.Null, Evaluate("null"));
        Assert.Equal(-125, Assert.IsType<TsFloat64Value>(Evaluate(" \t-12.5e1\r\n ")).Value);
        Assert.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(Assert.IsType<TsFloat64Value>(Evaluate("-0")).Value));
        Assert.Equal("a\n\tb\"\\c/é😀", Assert.IsType<TsStringValue>(
            Evaluate(""" "a\n\tb\"\\c\/é\uD83D\uDE00" """)).Value);
        var fields = Assert.IsType<TsObjectValue>(Evaluate("""{"x":1,"\u0078":2}""")).Value.Fields;
        Assert.Equal(2, Assert.IsType<TsFloat64Value>(Assert.Single(fields).Value).Value);
    }

    [Fact]
    public void DistinguishesMalformedDocuments()
    {
        var module = Compile("""
            function main(s: string): any {
                try { JSON.parse(s); return "unexpected-success"; }
                catch (e) { const error: any = e; return error.name; }
            }
            function uncaught(s: string): any { return JSON.parse(s); }
            function control(): any {
                try { throw "nearby"; }
                catch (e) { return e; }
            }
            """);
        var vm = new Vm();
        foreach (string malformed in new[] { "", "[1,]", "true false", "{n:1}" })
            Assert.Equal("SyntaxError", Assert.IsType<TsStringValue>(
                vm.Execute(module, "main", [TsValue.FromString(malformed)])).Value);
        Assert.Equal("Invalid JSON document", Assert.Throws<InvalidOperationException>(() =>
            vm.Execute(module, "uncaught", [TsValue.FromString("[1,]")])).Message);
        Assert.Equal("nearby", Assert.IsType<TsStringValue>(vm.Execute(module, "control")).Value);
    }

    [Fact]
    public void KeepsReceiverlessRoutes()
    {
        var module = Compile("""
            function direct(s: string): any { return JSON.parse(s)[0]; }
            function alias(s: string): any { const j = JSON; return j.parse(s)[0]; }
            function extracted(s: string): any { const p = JSON.parse; return p(s)[0]; }
            """);
        var vm = new Vm();
        foreach (string name in new[] { "direct", "alias", "extracted" })
        {
            var function = Assert.Single(module.Functions, f => f.Name == name);
            var ops = Decode(function.Instructions).ToArray();
            if (name == "extracted")
            {
                Assert.DoesNotContain(ops, op => op.Code == Opcodes.Call);
                var load = Assert.Single(ops, op => op.Code == Opcodes.LoadFunc);
                Assert.Equal("JSON::parse", function.StringConstants[load.A]);
                Assert.Equal(1, Assert.Single(ops, op => op.Code == Opcodes.CallDynamic).A);
            }
            else
            {
                Assert.DoesNotContain(ops, op => op.Code is Opcodes.CallDynamic or Opcodes.CallVirt);
                var call = Assert.Single(ops, op => op.Code == Opcodes.Call);
                Assert.Equal("JSON::parse", function.StringConstants[call.A]);
                Assert.Equal(1, call.B);
            }
            Assert.Equal(3, Assert.IsType<TsFloat64Value>(
                vm.Execute(module, name, [TsValue.FromString("[3]")])).Value);
        }
    }

    private static IEnumerable<(byte Code, int A, int B)> Decode(byte[] bytes)
    {
        for (int pos = 0; pos < bytes.Length;)
        {
            var code = bytes[pos];
            var size = OpcodeFormats.InstructionSize(code);
            int a = code is Opcodes.Call or Opcodes.LoadFunc or Opcodes.CallDynamic
                ? BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos + 1, 4)) : 0;
            int b = code == Opcodes.Call
                ? BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos + 5, 4)) : 0;
            yield return (code, a, b);
            pos += size;
        }
    }

    private static BytecodeModule Compile(string source)
    {
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(source).Tokenize());
        var program = parser.Parse();
        Assert.Empty(parser.Diagnostics);
        var binder = new Binder();
        var bound = binder.Bind(program);
        Assert.False(binder.Diagnostics.HasErrors, string.Join("; ", binder.Diagnostics.All));
        var module = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(module);
        return module;
    }
}
