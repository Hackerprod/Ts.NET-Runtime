using System.Buffers.Binary;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-58: the Tdz::<uninit> / Tdz::<check> builtins and bytecode image version 22. Hand-built images, so the
// format, verifier and VM rules are pinned independently of the IR emission (TdzTests).
public sealed class TdzImageTests
{
    private const string Uninit = "Tdz::<uninit>";
    private const string Check = "Tdz::<check>";

    private static void Int(List<byte> code, int value) => code.AddRange(BitConverter.GetBytes(value));

    private static void Op(List<byte> code, byte op, int a) { code.Add(op); Int(code, a); }

    private static void Call(List<byte> code, int name, int argc) { code.Add(Opcodes.Call); Int(code, name); Int(code, argc); }

    // main(): v = Tdz::<uninit>("x"); [Tdz::<check>(v, "x")]; return 7
    private static BytecodeModule Build(bool check, bool uninit = true, int checkArgc = 2, int uninitArgc = 1)
    {
        var code = new List<byte>();
        if (uninit)
        {
            Op(code, Opcodes.LoadConstString, 0);
            Call(code, 1, uninitArgc);
        }
        else code.Add(Opcodes.LoadConstNull);
        if (check)
        {
            Op(code, Opcodes.LoadConstString, 0);
            Call(code, 2, checkArgc);
        }
        code.Add(Opcodes.Pop);
        code.Add(Opcodes.LoadConstI32); Int(code, 7);
        code.Add(Opcodes.Return);
        return new BytecodeModule("m", [new BytecodeFunction("main", code.ToArray(), 0, 0, false, ["x", Uninit, Check], [], [], null, 4)]);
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

    [Fact]
    public void ModuleWithATdzCallRoundTripsAsVersion22()
    {
        var module = Build(check: false);
        BytecodeVerifier.Verify(module);
        Assert.True(BytecodeVerifier.HasTdzExtension(module));
        var bytes = Serialize(module);
        Assert.Equal(22, Version(bytes));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8, 4)));
        var loaded = Load(bytes);
        Assert.Equal(bytes, Serialize(loaded));
        Assert.Equal(7, Assert.IsType<TsInt32Value>(Run(loaded)).Value);
    }

    [Fact]
    public void CheckingTheSentinelThrowsACatchableReferenceError()
    {
        var module = Build(check: true);
        foreach (var image in new[] { module, Load(Serialize(module)) })
        {
            var error = Assert.Throws<TypeSharpScriptException>(() => Run(image));
            Assert.Equal("ReferenceError", error.ScriptClassName);
            Assert.Contains("Cannot access 'x' before initialization", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void CheckingAnOrdinaryValueIsANoOp()
    {
        var module = Build(check: true, uninit: false);
        Assert.Equal(7, Assert.IsType<TsInt32Value>(Run(module)).Value);
        Assert.Equal(7, Assert.IsType<TsInt32Value>(Run(Load(Serialize(module)))).Value);
    }

    [Fact]
    public void VersionEnvelopeIsSymmetric()
    {
        var bytes = Serialize(Build(check: false));
        // An image that contains a Tdz call but does not declare version 22 is rejected.
        var stripped = bytes.Take(4).Concat(bytes.Skip(8)).ToArray();
        Assert.Contains("version 22", Assert.Throws<BytecodeVerificationException>(() => Load(stripped)).Message);
        // A runtime that does not know a later version rejects it by version, not by garbage.
        var future = (byte[])bytes.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(future.AsSpan(4, 4), 99);
        Assert.Contains("Unsupported bytecode version", Assert.Throws<BytecodeVerificationException>(() => Load(future)).Message);
        // Declaring 22 without containing a Tdz call is rejected too.
        var plain = Serialize(new BytecodeModule("m", [new BytecodeFunction("main", [Opcodes.LoadConstI32, 1, 0, 0, 0, Opcodes.Return], 0, 0, false, [], [], [], null, 4)]));
        Assert.Equal(2, Version(plain));
        var declared = plain.Take(4).Concat(BitConverter.GetBytes(22)).Concat(plain.Skip(4)).ToArray();
        Assert.Contains("version 22", Assert.Throws<BytecodeVerificationException>(() => Load(declared)).Message);
    }

    [Fact]
    public void Version22WrapsVersion21AndVersion21ImagesStillLoad()
    {
        // A module with both a CheckReceiver and a Tdz call: 22 outermost, then 21.
        var code = new List<byte>();
        code.Add(Opcodes.LoadConstNull);
        Op(code, Opcodes.CheckReceiver, 0);
        code.Add(Opcodes.Pop);
        Op(code, Opcodes.LoadConstString, 0);
        Call(code, 1, 1);
        code.Add(Opcodes.Pop);
        code.Add(Opcodes.LoadConstI32); Int(code, 7);
        code.Add(Opcodes.Return);
        var both = new BytecodeModule("m", [new BytecodeFunction("main", code.ToArray(), 0, 0, false, ["x", Uninit, Check], [], [], null, 4)]);
        var bytes = Serialize(both);
        Assert.Equal(22, Version(bytes));
        Assert.Equal(21, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8, 4)));
        Assert.Equal(7, Assert.IsType<TsInt32Value>(new Interpreter(null, new VMRuntimeOptions { ThrowOnNullishMemberRead = false }).Execute(Load(bytes), "main")).Value);

        // A pre-RT-58 image (v21, guard only, no Tdz call) is unchanged and loads.
        var legacyCode = new byte[] { Opcodes.LoadConstNull, Opcodes.CheckReceiver, 0, 0, 0, 0, Opcodes.Pop, Opcodes.LoadConstI32, 7, 0, 0, 0, Opcodes.Return };
        var legacy = Serialize(new BytecodeModule("m", [new BytecodeFunction("main", legacyCode, 0, 0, false, ["x"], [], [], null, 4)]));
        Assert.Equal(21, Version(legacy));
        Assert.Equal(7, Assert.IsType<TsInt32Value>(new Interpreter(null, new VMRuntimeOptions { ThrowOnNullishMemberRead = false }).Execute(Load(legacy), "main")).Value);
    }

    [Fact]
    public void VerifierRequiresFixedArityForTheTdzOperands()
    {
        Assert.Contains("fixed-arity", Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(Build(check: false, uninitArgc: 2))).Message);
        Assert.Contains("fixed-arity", Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(Build(check: true, checkArgc: 1))).Message);
        Assert.Throws<BytecodeVerificationException>(() => Serialize(Build(check: false, uninitArgc: 0)));
    }
}
