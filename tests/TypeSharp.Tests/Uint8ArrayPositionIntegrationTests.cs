using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using TypeSharp.Semantics.TypeSystem;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class Uint8ArrayPositionIntegrationTests
{
    private static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "Uint8ArrayPosition", name + ".ts");

    [Theory]
    [InlineData("A01-fill", "fill-ok")]
    [InlineData("A02-copy-within", "copy-within-ok")]
    [InlineData("C01-represented", "represented-ok")]
    [InlineData("incumbent", "incumbent-ok")]
    [InlineData("nested", "nested-ok")]
    [InlineData("search", "search-ok")]
    [InlineData("with-direct", "with-direct-ok")]
    [InlineData("with", "with-ok")]
    public async Task MatchesFrozenNodeMarker(string fixture, string expected)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture(fixture)).BuildAsync();
        var actual = Assert.IsType<TsStringValue>(runtime.Invoke("main"));
        Assert.Equal(TsValueType.String, actual.ValueType);
        Assert.Equal(expected, actual.Value);
    }

    [Fact]
    public async Task WithReturnsConcreteIndependentByteArray()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("with")).BuildAsync();
        var value = Assert.IsType<TsUint8ArrayValue>(runtime.Invoke("copyResult"));
        Assert.Equal(TsValueType.Uint8Array, value.ValueType);
        Assert.Equal(new byte[] {20, 2}, value.Value);
    }

    [Theory]
    [InlineData("v.at()", "Expected 1 argument(s) but got 0")]
    [InlineData("v.includes()", "Expected between 1 and 2 argument(s) but got 0")]
    [InlineData("v.indexOf()", "Expected between 1 and 2 argument(s) but got 0")]
    [InlineData("v.lastIndexOf()", "Expected between 1 and 2 argument(s) but got 0")]
    [InlineData("v.fill()", "Expected between 1 and 3 argument(s) but got 0")]
    [InlineData("v.copyWithin(0)", "Expected between 2 and 3 argument(s) but got 1")]
    [InlineData("v.with(0)", "Expected 2 argument(s) but got 1")]
    [InlineData("v.at(\"0\")", "Argument 1: cannot assign")]
    [InlineData("v.includes(\"1\")", "Argument 1: cannot assign")]
    [InlineData("v.indexOf(1,\"0\")", "Argument 2: cannot assign")]
    [InlineData("v.lastIndexOf(1,\"0\")", "Argument 2: cannot assign")]
    [InlineData("v.fill(\"1\")", "Argument 1: cannot assign")]
    [InlineData("v.copyWithin(0,undefined)", "Argument 2: cannot assign")]
    [InlineData("v.with(0,\"1\")", "Argument 2: cannot assign")]
    public void RejectsMissingRequiredOrNonNumericArguments(string invocation, string expected)
    {
        var folder = Directory.CreateTempSubdirectory("typesharp-uint8-position-");
        try
        {
            var path = Path.Combine(folder.FullName, "main.ts");
            File.WriteAllText(path, $"function main() {{ let v: Uint8Array = new Uint8Array([1]); {invocation}; }}");
            var compilation = Parse(path);
            compilation.Bind();
            Assert.StartsWith(expected, Assert.Single(compilation.Diagnostics.GetErrors()).Message);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void BindsAtResultAndKeepsReceiverFirstArityWithoutPadding()
    {
        var folder = Directory.CreateTempSubdirectory("typesharp-uint8-position-");
        try
        {
            var path = Path.Combine(folder.FullName, "main.ts");
            File.WriteAllText(path, """
                function atResult(v: Uint8Array) { return v.at(0); }
                function omitted(v: Uint8Array) { return v.lastIndexOf(7); }
                function explicitUndefined(v: Uint8Array) { return v.lastIndexOf(7,undefined); }
                function copied(v: Uint8Array) { return v.with(0,6); }
                """);
            var compilation = Parse(path);
            var bound = compilation.Bind();
            Assert.Empty(compilation.Diagnostics.GetErrors());
            var source = Assert.Single(bound.Values);
            var function = Assert.Single(source.Members.OfType<BoundFunctionDeclaration>(), f => f.Symbol.Name == "atResult");
            var block = Assert.IsType<BoundBlockStatement>(function.Body);
            var ret = Assert.IsType<BoundReturnStatement>(Assert.Single(block.Statements));
            var call = Assert.IsType<BoundCallExpression>(ret.Value);
            var union = Assert.IsType<TsUnionType>(call.Type);
            Assert.Equal(new TsType[] { TsType.Number, TsType.Undefined }, union.Types);

            var ir = new IRGenerator().Generate(source);
            CheckCall(ir, "omitted", "Uint8Array::lastIndexOf", 2);
            CheckCall(ir, "explicitUndefined", "Uint8Array::lastIndexOf", 3);
            CheckCall(ir, "copied", "Uint8Array::with", 3);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static TypeScriptCompilation Parse(string path)
    {
        var compilation = new TypeScriptCompilation(Path.GetDirectoryName(path)!);
        compilation.AddSourceFile(path);
        compilation.Parse();
        Assert.Empty(compilation.Diagnostics.GetErrors());
        return compilation;
    }

    private static void CheckCall(ModuleIR module, string function, string target, int arity)
    {
        var ir = Assert.Single(module.Functions, candidate => candidate.Name == function);
        var call = Assert.Single(ir.Blocks.SelectMany(b => b.Instructions), i =>
            i.Opcode == Opcode.Call && Equals(i.OperandObject, target));
        Assert.Equal(arity, call.Operand1);
    }
}
