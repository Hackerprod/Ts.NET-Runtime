using System.Buffers.Binary;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-52: the IterOp instruction (lazy for...of) and bytecode image version 23. Hand-built images, so the format,
// verifier and VM rules are pinned independently of the IR emission (LazyForOfTests).
public sealed class IterImageTests
{
    private static void Int(List<byte> code, int value) => code.AddRange(BitConverter.GetBytes(value));

    private static void Op(List<byte> code, byte op, int a) { code.Add(op); Int(code, a); }

    private static BytecodeFunction Main(List<byte> code) =>
        new("main", code.ToArray(), 0, 0, false, ["ab"], [], [], null, 4);

    // main(): it = IterOp(open, "ab"); IterOp(step, it); return IterOp(value, it)   => "a"
    private static BytecodeModule Build(int operand = 0, byte second = Opcodes.Dup)
    {
        var code = new List<byte>();
        Op(code, Opcodes.LoadConstString, 0);
        Op(code, Opcodes.IterOp, operand);
        code.Add(second);
        Op(code, Opcodes.IterOp, 1);
        code.Add(Opcodes.Pop);
        Op(code, Opcodes.IterOp, 2);
        code.Add(Opcodes.Return);
        return new BytecodeModule("m", [Main(code)]);
    }

    private static byte[] Serialize(BytecodeModule module)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, module);
        return stream.ToArray();
    }

    private static BytecodeModule Load(byte[] bytes) => BytecodeSerializer.Deserialize(new MemoryStream(bytes));

    private static int Version(byte[] bytes) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4, 4));

    private static TsValue? Run(BytecodeModule module) => new Interpreter().Execute(module, "main");

    private static BytecodeModule Plain(byte[] code) =>
        new("m", [new BytecodeFunction("main", code, 0, 0, false, [], [], [], null, 4)]);

    [Fact]
    public void ModuleWithAnIterOpRoundTripsAsVersion23()
    {
        var module = Build();
        BytecodeVerifier.Verify(module);
        Assert.True(BytecodeVerifier.HasIterExtension(module));
        var bytes = Serialize(module);
        Assert.Equal(23, Version(bytes));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8, 4)));
        var loaded = Load(bytes);
        Assert.Equal(bytes, Serialize(loaded));
        Assert.Equal("a", Assert.IsType<TsStringValue>(Run(loaded)).Value);
    }

    [Fact]
    public void ImageWithoutIterOpKeepsItsVersionAndBytes()
    {
        var plain = Plain([Opcodes.LoadConstI32, 1, 0, 0, 0, Opcodes.Return]);
        Assert.False(BytecodeVerifier.HasIterExtension(plain));
        Assert.Equal(2, Version(Serialize(plain)));
    }

    [Fact]
    public void VersionEnvelopeIsSymmetric()
    {
        var bytes = Serialize(Build());
        var stripped = bytes.Take(4).Concat(bytes.Skip(8)).ToArray();
        Assert.Contains("version 23", Assert.Throws<BytecodeVerificationException>(() => Load(stripped)).Message);
        foreach (var claimed in new[] { 22, 21, 2 })
        {
            var wrong = bytes.Take(4).Concat(BitConverter.GetBytes(claimed)).Concat(bytes.Skip(8)).ToArray();
            Assert.Throws<BytecodeVerificationException>(() => Load(wrong));
        }
        var future = (byte[])bytes.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(future.AsSpan(4, 4), 99);
        Assert.Throws<BytecodeVerificationException>(() => Load(future));
        var plain = Serialize(Plain([Opcodes.LoadConstI32, 1, 0, 0, 0, Opcodes.Return]));
        var declared = plain.Take(4).Concat(BitConverter.GetBytes(23)).Concat(plain.Skip(4)).ToArray();
        Assert.Contains("version 23", Assert.Throws<BytecodeVerificationException>(() => Load(declared)).Message);
        var doubled = bytes.Take(4).Concat(BitConverter.GetBytes(23)).Concat(bytes.Skip(4)).ToArray();
        Assert.Throws<BytecodeVerificationException>(() => Load(doubled));
    }

    [Fact]
    public void Version23WrapsVersion22AndOlderImagesStillLoad()
    {
        var code = new List<byte>();
        Op(code, Opcodes.LoadConstString, 0);
        Op(code, Opcodes.Call, 1); Int(code, 1);
        code.Add(Opcodes.Pop);
        Op(code, Opcodes.LoadConstString, 0);
        Op(code, Opcodes.IterOp, 0);
        code.Add(Opcodes.Pop);
        code.Add(Opcodes.LoadConstI32); Int(code, 7);
        code.Add(Opcodes.Return);
        var both = new BytecodeModule("m", [new BytecodeFunction("main", code.ToArray(), 0, 0, false, ["x", "Tdz::<uninit>"], [], [], null, 4)]);
        var bytes = Serialize(both);
        Assert.Equal(23, Version(bytes));
        Assert.Equal(22, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8, 4)));
        Assert.Equal(7, Assert.IsType<TsInt32Value>(Run(Load(bytes))).Value);

        var v22 = Serialize(new BytecodeModule("m", [new BytecodeFunction("main",
            [Opcodes.LoadConstString, 0, 0, 0, 0, Opcodes.Call, 0, 0, 0, 0, 1, 0, 0, 0, Opcodes.Pop, Opcodes.LoadConstI32, 7, 0, 0, 0, Opcodes.Return],
            0, 0, false, ["Tdz::<uninit>"], [], [], null, 4)]));
        Assert.Equal(22, Version(v22));
        Assert.Equal(7, Assert.IsType<TsInt32Value>(Run(Load(v22))).Value);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(-1)]
    [InlineData(99)]
    public void VerifierRejectsAnOperandOutOfRange(int operand) =>
        Assert.Contains("invalid iteration operation", Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(Build(operand))).Message);

    [Fact]
    public void TruncatedOperandIsRejected()
    {
        var code = new List<byte> { Opcodes.LoadConstNull, Opcodes.IterOp, 0, 0 };
        Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(Plain(code.ToArray())));
    }

    [Fact]
    public void IterOpOnAnEmptyStackIsRejectedByTheVerifier()
    {
        var code = new List<byte>();
        Op(code, Opcodes.IterOp, 1);
        code.Add(Opcodes.Return);
        Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(Plain(code.ToArray())));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void StepValueAndCloseOnANonIteratorAreScriptErrors(int operand)
    {
        var code = new List<byte> { Opcodes.LoadConstI32, 5, 0, 0, 0 };
        Op(code, Opcodes.IterOp, operand);
        code.Add(Opcodes.Return);
        var module = Plain(code.ToArray());
        foreach (var image in new[] { module, Load(Serialize(module)) })
        {
            var error = Assert.Throws<TypeSharpScriptException>(() => Run(image));
            Assert.Equal("TypeError", error.ScriptClassName);
        }
    }

    [Fact]
    public void OpenOnNullKeepsTheRt61TypeError()
    {
        var code = new List<byte> { Opcodes.LoadConstNull };
        Op(code, Opcodes.IterOp, 0);
        code.Add(Opcodes.Return);
        var error = Assert.Throws<TypeSharpScriptException>(() => Run(Plain(code.ToArray())));
        Assert.Equal("TypeError", error.ScriptClassName);
        Assert.Contains("null is not iterable", error.Message, StringComparison.Ordinal);
    }
}
