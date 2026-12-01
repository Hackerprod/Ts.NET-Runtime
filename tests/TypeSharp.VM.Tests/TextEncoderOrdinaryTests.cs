using System.Buffers.Binary;
using System.Reflection;
using TypeSharp.IR;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Context = TypeSharp.VM.Interpreter.ExecutionContext;
using Limits = TypeSharp.VM.Interpreter.VMRuntimeLimits;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

public sealed class TextEncoderOrdinaryTests
{
    private const string Construct = "<text-encoder>::construct";
    private const string Encode = "<text-encoder>::encode";
    private const string Entry = """
        function setup(): any { return new TextEncoder(); }
        function main(s: string): any { return new TextEncoder().encode(s); }
        function checkedEncode(s: string): any {
            try { return new TextEncoder().encode(s); }
            catch (e) { const error: any = e; return error.name; }
        }
        """;

    [Fact]
    public void RetainedLogicalChargeAndPendingReservationTransfer()
    {
        var module = Compile(Entry);
        var vm = new Vm();
        using var context = vm.CreateContext();
        Assert.NotNull(vm.Execute(module, "setup", context: context));
        Assert.Equal(96, context.Heap.LogicalBytes);
        Assert.Equal(0, PendingValue(context, "PendingUint8ArrayBytes"));

        var first = Bytes(vm, context, module, "é");
        Assert.Equal<byte>([195, 169], first.Value);
        Assert.Equal(296, context.Heap.LogicalBytes);
        Assert.Equal(0, PendingValue(context, "PendingUint8ArrayBytes"));

        // Host-passed primitive string keeps the exact lone code unit; no parser assumptions.
        var second = Bytes(vm, context, module, "x\uD800z");
        Assert.Equal<byte>([120, 239, 191, 189, 122], second.Value);
        Assert.NotSame(first.Value, second.Value);
        Assert.Equal(496, context.Heap.LogicalBytes);
        Assert.Equal(0, PendingValue(context, "PendingUint8ArrayBytes"));
    }

    [Fact]
    public void MemoryLimitsAndExistingPendingLedgersBeforeAllocation()
    {
        var module = Compile(Entry);
        var vm = new Vm();
        foreach (var pair in new[] { (Vm: 199, Heap: 200), (Vm: 200, Heap: 199) })
        {
            using var context = new Context(new Limits { MaximumMemoryBytes = pair.Vm }, new TsHeap(pair.Heap));
            AssertRangeError(vm, context, module, "é");
            Assert.Equal(96, context.Heap.LogicalBytes);
            Assert.Equal(0, PendingValue(context, "PendingUint8ArrayBytes"));
        }
        foreach (int ledger in new[] { -1, 0, 1, 2 })
        {
            using var context = new Context(new Limits { MaximumMemoryBytes = 200 }, new TsHeap(200));
            if (ledger == 0) Pending("PendingNativeStringBytes").SetValue(context, 1L);
            if (ledger == 1) Pending("PendingBigIntBytes").SetValue(context, 1L);
            if (ledger == 2) Pending("PendingUint8ArrayBytes").SetValue(context, 1L);
            if (ledger < 0)
            {
                Assert.Equal<byte>([65], Bytes(vm, context, module, "A").Value);
                Assert.Equal(200, context.Heap.LogicalBytes);
            }
            else
            {
                AssertRangeError(vm, context, module, "A");
                Assert.Equal(96, context.Heap.LogicalBytes);
            }
            Assert.Equal(ledger == 0 ? 1 : 0, PendingValue(context, "PendingNativeStringBytes"));
            Assert.Equal(ledger == 1 ? 1 : 0, PendingValue(context, "PendingBigIntBytes"));
            Assert.Equal(ledger == 2 ? 1 : 0, PendingValue(context, "PendingUint8ArrayBytes"));
        }
        using var receiverLimit = new Context(new Limits { MaximumMemoryBytes = 95 }, new TsHeap(200));
        AssertRangeError(vm, receiverLimit, module, "A");
        Assert.Equal(0, receiverLimit.Heap.LogicalBytes);
        Assert.Equal(0, PendingValue(receiverLimit, "PendingUint8ArrayBytes"));
    }

    [Fact]
    public void InstructionLimitAndCancellationPropagate()
    {
        var module = Compile(Entry);
        var vm = new Vm();
        using var nearby = vm.CreateContext();
        Assert.Equal<byte>([195, 169], Bytes(vm, nearby, module, "é").Value);
        // Last VM instruction after encode is RET. Removing its budget and
        // one output-byte debit reaches the emission charge after reservation.
        long budget = nearby.InstructionCount - 2;
        using var limited = new Context(new Limits { MaximumInstructions = budget }, new TsHeap());
        Assert.Equal("Execution limit exceeded",
            Assert.Throws<InvalidOperationException>(() => Bytes(vm, limited, module, "é")).Message);
        Assert.Equal(budget - 2, limited.InstructionCount);
        Assert.Equal(96, limited.Heap.LogicalBytes);
        Assert.Equal(0, PendingValue(limited, "PendingUint8ArrayBytes"));

        using var canceled = new Context(new Limits(), new TsHeap());
        var cancellation = Assert.IsType<CancellationTokenSource>(typeof(Context)
            .GetField("_cts", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(canceled));
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => Bytes(vm, canceled, module, "é"));
        Assert.Equal(0, canceled.Heap.LogicalBytes);
        Assert.Equal(0, PendingValue(canceled, "PendingUint8ArrayBytes"));
    }

    [Fact]
    public void CompilerEmittedOperandsKeepNativeAndManagedDispatchDistinct()
    {
        var native = Compile("""
            function main(): any {
                let encoder = new TextEncoder();
                encoder.encode();
                return encoder.encode("Hi!");
            }
            """);
        var managed = Compile("""
            class TextEncoder { encode(s: string): string { return "local:" + s; } }
            function main(): any { let encoder = new TextEncoder(); return encoder.encode("Hi!"); }
            """);
        Assert.Equal(new[] { (Opcodes.NewObject, Construct, 0), (Opcodes.Call, Encode, 1),
            (Opcodes.Call, Encode, 2) }, Operands(native));
        var managedOps = Operands(managed);
        Assert.Contains((Opcodes.NewObject, "TextEncoder", 0), managedOps);
        Assert.Contains(managedOps, op => op.Item2 == "TextEncoder::encode" && op.Item3 == 2);
        Assert.DoesNotContain(managedOps, op => op.Item2 is Construct or Encode);
        var vm = new Vm();
        Assert.Equal<byte>([72, 105, 33], Assert.IsType<TsUint8ArrayValue>(vm.Execute(native, "main")).Value);
        Assert.Equal("local:Hi!", Assert.IsType<TsStringValue>(vm.Execute(managed, "main")).Value);
    }

    private static PropertyInfo Pending(string name) =>
        typeof(Context).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static long PendingValue(Context context, string name) =>
        (long)Pending(name).GetValue(context)!;

    private static void AssertRangeError(Vm vm, Context context, BytecodeModule module, string value) =>
        Assert.Equal("RangeError", Assert.IsType<TsStringValue>(
            vm.Execute(module, "checkedEncode", [TsValue.FromString(value)], context)).Value);

    private static TsUint8ArrayValue Bytes(Vm vm, Context context, BytecodeModule module, string value) =>
        Assert.IsType<TsUint8ArrayValue>(vm.Execute(module, "main", [TsValue.FromString(value)], context));

    private static (byte, string, int)[] Operands(BytecodeModule module)
    {
        var fn = Assert.Single(module.Functions, f => f.Name == "main");
        var ops = new List<(byte, string, int)>();
        var bytes = fn.Instructions;
        for (int i = 0; i < bytes.Length; i += OpcodeFormats.InstructionSize(bytes[i]))
            if (bytes[i] is Opcodes.NewObject or Opcodes.Call or Opcodes.CallVirt)
                ops.Add((bytes[i], fn.StringConstants[BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i + 1))],
                    BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i + 5))));
        return ops.ToArray();
    }

    private static BytecodeModule Compile(string source)
    {
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(source).Tokenize());
        var program = parser.Parse();
        Assert.Empty(parser.Diagnostics);
        var binder = new TypeSharp.Semantics.Binder.Binder();
        var bound = binder.Bind(program);
        Assert.False(binder.Diagnostics.HasErrors, string.Join("; ", binder.Diagnostics.All));
        var module = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(module);
        return module;
    }
}
