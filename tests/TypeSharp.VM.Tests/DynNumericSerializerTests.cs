using System.Buffers.Binary;
using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

// GC-04 Layer 2: DynBinary/DynUnary require bytecode version 19, written only when used.
public sealed class DynNumericSerializerTests
{
    private const string DynSource = "function main(a: any, b: any): any { return a / b; }";
    private const string PlainSource = "function main(a: int32, b: int32): int32 { return a - b; }";

    [Fact]
    public void DynamicModuleRoundTripsWithVersion19Marker()
    {
        var module = Compile(DynSource);
        var wire = Serialize(module);
        Assert.Equal(19, BinaryPrimitives.ReadInt32LittleEndian(wire.AsSpan(4)));
        var loaded = BytecodeSerializer.Deserialize(new MemoryStream(wire));
        Assert.Equal(wire, Serialize(loaded));
        var result = new Vm().Execute(loaded, "main", [TsValue.FromInt32(3), TsValue.FromInt32(2)]);
        Assert.Equal(1.5d, Assert.IsType<TsFloat64Value>(result).Value);
    }

    [Fact]
    public void ModuleWithoutDynamicInstructionsKeepsOldVersionBytes()
    {
        var wire = Serialize(Compile(PlainSource));
        Assert.NotEqual(19, BinaryPrimitives.ReadInt32LittleEndian(wire.AsSpan(4)));
        BytecodeSerializer.Deserialize(new MemoryStream(wire));
    }

    [Fact]
    public void MarkerWithoutInstructionsIsRejected()
    {
        var wire = Serialize(Compile(PlainSource));
        // Insert the marker right after the magic: version 19 first, then the real version.
        var patched = wire[..4].Concat(BitConverter.GetBytes(19)).Concat(wire[4..]).ToArray();
        Assert.Throws<BytecodeVerificationException>(() => BytecodeSerializer.Deserialize(new MemoryStream(patched)));
    }

    [Fact]
    public void InstructionsWithoutMarkerAreRejected()
    {
        var wire = Serialize(Compile(DynSource));
        var stripped = wire[..4].Concat(wire[8..]).ToArray();
        Assert.Throws<BytecodeVerificationException>(() => BytecodeSerializer.Deserialize(new MemoryStream(stripped)));
    }

    [Fact]
    public void GeneratorUsingDynamicInstructionsVerifiesAndRuns()
    {
        var module = Compile("function* g(a: any, b: any): any { yield -a; yield a - b; yield a / b; let q: any = a; q++; yield q; } function main(a: any, b: any): any { const it = g(a, b); it.next(); it.next(); return it.next().value; }");
        BytecodeVerifier.Verify(module);
        var result = new Vm().Execute(module, "main", [TsValue.FromInt32(10), TsValue.FromInt32(4)]);
        Assert.Equal(2.5d, Assert.IsType<TsFloat64Value>(result).Value);
    }

    private static byte[] Serialize(BytecodeModule module)
    {
        using var ms = new MemoryStream();
        BytecodeSerializer.Serialize(ms, module);
        return ms.ToArray();
    }

    private static BytecodeModule Compile(string source)
    {
        var tokens = new Lexer(source).Tokenize();
        var parser = new Parser(tokens);
        var binder = new Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.DoesNotContain(tokens, token => token.Kind == TokenKind.Error);
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var module = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(module);
        return module;
    }
}
