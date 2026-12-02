using System.Buffers.Binary;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-55 stage 3b: the CheckReceiver instruction (0xDE) and bytecode image version 21. Hand-built images, so the
// format and verifier rules are pinned independently of the IR emission (NullishReceiverGuardTests).
public sealed class NullishReceiverImageTests
{
    // main(): push null; CheckReceiver "x"; Pop; return 7
    private static BytecodeModule GuardedModule(byte[]? code = null, ClassLineage? lineage = null)
    {
        code ??= [Opcodes.LoadConstNull, Opcodes.CheckReceiver, 0, 0, 0, 0, Opcodes.Pop, Opcodes.LoadConstI32, 7, 0, 0, 0, Opcodes.Return];
        var module = new BytecodeModule("m", [new BytecodeFunction("main", code, 0, 0, false, ["x"], [], [], null, 4)]);
        if (lineage != null) module.ClassLineage = lineage;
        return module;
    }

    private static byte[] Serialize(BytecodeModule module)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, module);
        return stream.ToArray();
    }

    private static BytecodeModule Load(byte[] bytes) => BytecodeSerializer.Deserialize(new MemoryStream(bytes));

    private static TsValue? Run(BytecodeModule module, bool throwOnNullishRead) =>
        new Interpreter(null, new VMRuntimeOptions { ThrowOnNullishMemberRead = throwOnNullishRead }).Execute(module, "main");

    [Fact]
    public void ModuleWithAGuardRoundTripsAsVersion21AndRunsBothWays()
    {
        var module = GuardedModule();
        BytecodeVerifier.Verify(module);
        var bytes = Serialize(module);
        Assert.Equal(21, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4, 4)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8, 4)));
        var loaded = Load(bytes);
        Assert.Equal(bytes, Serialize(loaded));

        foreach (var image in new[] { module, loaded })
        {
            var error = Assert.Throws<TypeSharpScriptException>(() => Run(image, true));
            Assert.Equal("TypeError", error.ScriptClassName);
            Assert.Contains("Cannot read properties of null (reading 'x')", error.Message, StringComparison.Ordinal);
            Assert.Equal(7, Assert.IsType<TsInt32Value>(Run(image, false)).Value);
        }
    }

    [Fact]
    public void GuardIsATrueNoOpForAValidReceiver()
    {
        // The receiver stays on the stack: push 5; check; pop; return 7.
        var module = GuardedModule([Opcodes.LoadConstI32, 5, 0, 0, 0, Opcodes.CheckReceiver, 0, 0, 0, 0, Opcodes.Pop,
            Opcodes.LoadConstI32, 7, 0, 0, 0, Opcodes.Return]);
        Assert.Equal(7, Assert.IsType<TsInt32Value>(Run(module, true)).Value);
        Assert.Equal(7, Assert.IsType<TsInt32Value>(Run(Load(Serialize(module)), true)).Value);
    }

    [Fact]
    public void UndefinedReceiverReportsUndefined()
    {
        var module = GuardedModule([Opcodes.LoadConstVoid, Opcodes.CheckReceiver, 0, 0, 0, 0, Opcodes.Pop, Opcodes.ReturnVoid]);
        var error = Assert.Throws<TypeSharpScriptException>(() => Run(module, true));
        Assert.Contains("Cannot read properties of undefined (reading 'x')", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void VersionEnvelopeIsSymmetric()
    {
        var bytes = Serialize(GuardedModule());
        // An image that contains the instruction but does not declare version 21 is rejected.
        var stripped = bytes.Take(4).Concat(bytes.Skip(8)).ToArray();
        Assert.Contains("version 21", Assert.Throws<BytecodeVerificationException>(() => Load(stripped)).Message);
        // A runtime that does not know a later version rejects it by version, not by garbage.
        var future = (byte[])bytes.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(future.AsSpan(4, 4), 99);
        Assert.Contains("Unsupported bytecode version", Assert.Throws<BytecodeVerificationException>(() => Load(future)).Message);
        // Declaring 21 without containing the instruction is rejected too.
        var plain = Serialize(new BytecodeModule("m", [new BytecodeFunction("main", [Opcodes.LoadConstI32, 1, 0, 0, 0, Opcodes.Return], 0, 0, false, [], [], [], null, 4)]));
        var declared = plain.Take(4).Concat(BitConverter.GetBytes(21)).Concat(plain.Skip(4)).ToArray();
        Assert.Contains("version 21", Assert.Throws<BytecodeVerificationException>(() => Load(declared)).Message);
    }

    [Fact]
    public void ModulesWithoutAGuardKeepTheirIncumbentVersion()
    {
        var plain = Serialize(new BytecodeModule("m", [new BytecodeFunction("main", [Opcodes.LoadConstI32, 1, 0, 0, 0, Opcodes.Return], 0, 0, false, [], [], [], null, 4)]));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(4, 4)));
    }

    [Fact]
    public void Version21WrapsTheLineageEnvelopeAndVersion20ImagesStillLoad()
    {
        var lineage = new ClassLineage([new ClassBaseRow("B", "A"), new ClassBaseRow("A", "")]);
        var both = Serialize(GuardedModule(lineage: lineage));
        Assert.Equal(21, BinaryPrimitives.ReadInt32LittleEndian(both.AsSpan(4, 4)));
        Assert.Equal(20, BinaryPrimitives.ReadInt32LittleEndian(both.AsSpan(8, 4)));
        Assert.Equal(lineage.Rows, Load(both).ClassLineage!.Rows);

        // A pre-3b image (lineage only, version 20, no guard) is unchanged and loads.
        var legacy = Serialize(new BytecodeModule("m", [new BytecodeFunction("main", [Opcodes.LoadConstI32, 1, 0, 0, 0, Opcodes.Return], 0, 0, false, [], [], [], null, 4)])
        {
            ClassLineage = lineage,
        });
        Assert.Equal(20, BinaryPrimitives.ReadInt32LittleEndian(legacy.AsSpan(4, 4)));
        Assert.Equal(1, Assert.IsType<TsInt32Value>(Run(Load(legacy), true)).Value);
    }

    [Fact]
    public void VerifierRejectsAnEmptyStackAndABadStringIndex()
    {
        // CheckReceiver peeks the operand stack: with nothing pushed it must not verify (it would read a stale slot).
        var empty = GuardedModule([Opcodes.CheckReceiver, 0, 0, 0, 0, Opcodes.ReturnVoid]);
        Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(empty));
        Assert.Throws<BytecodeVerificationException>(() => Serialize(empty));

        var badIndex = GuardedModule([Opcodes.LoadConstNull, Opcodes.CheckReceiver, 9, 0, 0, 0, Opcodes.Pop, Opcodes.ReturnVoid]);
        Assert.Contains("string index", Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(badIndex)).Message);

        var truncated = GuardedModule([Opcodes.LoadConstNull, Opcodes.CheckReceiver, 0, 0]);
        Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(truncated));
    }
}
