using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text.Json;
using TypeSharp.Hosting;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class OrdinaryIndexTests
{
    private static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "OrdinaryIndex", name + ".ts");

    [Theory]
    [InlineData("represented-read", """[11,12,13,14,15,16,17,"RKTOFN"]""")]
    [InlineData("represented-write", """[9,9,"RKVC"]""")]
    [InlineData("represented-errors", """[["TypeError","sentinel"],1,"TVRX"]""")]
    [InlineData("represented-optional", """[undefined,6,"RRKC"]""")]
    [InlineData("represented-own-mutated", """[1,1,5,"TU"]""")]
    [InlineData("represented-primitives", """[1,2,3,4]""")]
    [InlineData("represented-control", """[7,7,2,3,4,5,true,8,"b"]""")]
    [InlineData("represented-map-control", """[6,false,""]""")]
    [InlineData("source-role-neighbors-discriminator", """[7,8,22,21,21,3,3,3,3,"RW"]""")]
    [InlineData("source-role-destructure-verified", """[undefined,undefined,undefined,7,7,undefined,""]""")]
    [InlineData("nested-and-order-verified", """[9,undefined,"rhs",7,20,7,20,"IAXTVU"]""")]
    [InlineData("recursive-capture-verified", """[1,7,7,2,9,30,2,"RSKIRSVKIB"]""")]
    [InlineData("structured-index-verified", """[1,7,7,true,7,"KKK"]""")]
    [InlineData("native-boundary", """[undefined,14,"b","b",true,2,0,undefined,3,undefined,"TTT"]""")]
    public async Task DirectAndAdjacentRoles(string name, string expected)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture(name)).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
    }

    [Fact]
    public async Task InstalledStructuredBodyKeepsOffsetsAndRoundTrips()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder()
            .AddSourceFile(Fixture("structured-index-verified")).BuildAsync();
        var linked = runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!);
        var fn = Assert.Single(linked.Functions, f => f.IsGenerator);
        Assert.Equal(Opcodes.GStart, fn.Instructions[0]);
        var decoded = new List<byte>();
        for (int at = 0; at < fn.Instructions.Length; at += OpcodeFormats.InstructionSize(fn.Instructions[at]))
            decoded.Add(fn.Instructions[at]);
        Assert.Equal(new[] { Opcodes.LoadOrdinaryIndex, Opcodes.StoreOrdinaryIndex, Opcodes.LoadOrdinaryIndex },
            decoded.Where(op => op is Opcodes.LoadOrdinaryIndex or Opcodes.StoreOrdinaryIndex));
        var bytes = Save(linked);
        Assert.Equal(14, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)));
        using var stream = new MemoryStream(bytes);
        var restored = BytecodeSerializer.Deserialize(stream);
        Assert.Equal(stream.Length, stream.Position);
        Assert.Equal(bytes, Save(restored));
        var vm = new Interpreter();
        for (int i = 0; i < 2; i++)
            Assert.Equal("""[1,7,7,true,7,"KKK"]""", Show(vm.Execute(restored, "main")));
    }

    [Fact]
    public async Task ForeignRetiredAndHostObjectsDoNotAcquireIndexConversion()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("realm")).BuildAsync();
        var source = runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!);
        var vm = new Interpreter();
        using var one = vm.CreateContext();
        using var two = vm.CreateContext();
        var (retired, saved) = CheckLanes(vm, source, one, two);
        for (int i = 0; i < 12 && retired.IsAlive; i++)
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        }
        Assert.False(retired.IsAlive);
        Field(saved, "count", "1");
        GC.KeepAlive(one);
        GC.KeepAlive(two);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference, TsObjectValue) CheckLanes(Interpreter vm, BytecodeModule source,
        TypeSharp.VM.Interpreter.ExecutionContext one, TypeSharp.VM.Interpreter.ExecutionContext two)
    {
        var old = Copy(source);
        var newer = Copy(source);
        var receiver = Object(vm.Execute(old, "makeReceiver", context: one));
        var key = Object(vm.Execute(old, "makeKey", context: one));
        Assert.Equal("3", Show(vm.Execute(old, "read", [receiver, key], one)));
        var otherReceiver = Object(vm.Execute(old, "makeReceiver", context: two));
        var otherKey = Object(vm.Execute(old, "makeKey", context: two));
        Assert.Equal("11", Show(vm.Execute(old, "read", [otherReceiver, key], two)));
        Assert.Equal("11", Show(vm.Execute(old, "read", [receiver, otherKey], two)));
        Assert.Equal("11", Show(vm.Execute(newer, "read", [receiver, key], one)));
        var host = Object(TsValue.FromObject(vm.Heap.AllocateObject("Object")));
        host.Value.SetField("TypeSharp.VM.Memory.TsObject", TsValue.FromInt32(19));
        Assert.Equal("19", Show(vm.Execute(old, "read", [host, key], one)));
        Assert.Equal("11", Show(vm.Execute(old, "read", [receiver, host], one)));
        Field(key, "count", "1");
        Field(otherKey, "count", "0");
        return (new WeakReference(old), key);
    }

    [Fact]
    public async Task HookAndBudgetFailuresLeaveCapturedFieldAndCanRetry()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("realm")).BuildAsync();
        var source = Copy(runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!));
        var limits = new VMRuntimeLimits();
        var vm = new Interpreter(limits);
        using var context = vm.CreateContext();
        var key = Object(vm.Execute(source, "makeKey", context: context));
        var receiver = Object(vm.Execute(source, "makeReceiver", context: context));
        var args = new TsValue[] { receiver, key, TsValue.FromInt32(7) };
        key.Value.SetField("fail", TsValue.FromBool(true));
        Assert.Contains("hook", Assert.Throws<InvalidOperationException>(() => vm.Execute(source, "store", args, context)).Message);
        Field(receiver, "slot", "3");
        Field(key, "count", "1");
        Assert.Equal(0, context.PendingNativeStringBytes);
        key.Value.SetField("fail", TsValue.FromBool(false));

        limits.MaximumInstructions = context.InstructionCount + 4;
        Assert.Contains("Execution limit", Assert.Throws<InvalidOperationException>(() => vm.Execute(source, "store", args, context)).Message);
        limits.MaximumInstructions = long.MaxValue;
        Field(receiver, "slot", "3");
        Assert.Equal(0, context.PendingNativeStringBytes);

        limits.MaximumMemoryBytes = context.Heap.LogicalBytes + 32;
        Assert.Contains("Memory limit", Assert.Throws<InvalidOperationException>(() => vm.Execute(source, "store", args, context)).Message);
        limits.MaximumMemoryBytes = long.MaxValue;
        Field(receiver, "slot", "3");
        Field(key, "count", "1");
        Assert.Equal(0, context.PendingNativeStringBytes);

        Assert.Equal("7", Show(vm.Execute(source, "store", args, context)));
        Field(receiver, "slot", "7");
        Field(receiver, "TypeSharp.VM.Memory.TsObject", "11");
        Field(key, "count", "2");
        Assert.Equal(0, context.PendingNativeStringBytes);

        var numeric = Object(vm.Execute(source, "makeNumericKey", context: context));
        var numberArgs = new TsValue[] { receiver, numeric, TsValue.FromInt32(5) };
        limits.MaximumMemoryBytes = context.Heap.LogicalBytes + 400;
        Assert.Contains("Memory limit", Assert.Throws<InvalidOperationException>(() =>
            vm.Execute(source, "store", numberArgs, context)).Message);
        limits.MaximumMemoryBytes = long.MaxValue;
        Field(numeric, "count", "1"); // hook ran but formatting failed before the store
        Field(receiver, "5", "undefined");
        Assert.Equal(0, context.PendingNativeStringBytes);
        Assert.Equal("5", Show(vm.Execute(source, "store", numberArgs, context)));
        Field(numeric, "count", "2");
        Field(receiver, "5", "5");
    }

    [Fact]
    public async Task CancelledReloadLeavesPublishedOrdinaryIndexImageAvailable()
    {
        var directory = Directory.CreateTempSubdirectory("ts-r14-reload-");
        var path = Path.Combine(directory.FullName, "realm.ts");
        var source = await File.ReadAllTextAsync(Fixture("realm"));
        await File.WriteAllTextAsync(path, source);
        try
        {
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).EnableHotReload()
                .ConfigureHotReload(options => options.DebounceInterval = TimeSpan.FromMinutes(1)).BuildAsync();
            var original = runtime.ActiveGeneration;
            Assert.Equal("3", Show(runtime.Invoke("main")));
            await File.WriteAllTextAsync(path, source.Replace("slot: 3", "slot: 42", StringComparison.Ordinal));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                runtime.ReloadAsync(path, new CancellationToken(canceled: true)));
            Assert.Same(original, runtime.ActiveGeneration);
            Assert.Equal("3", Show(runtime.Invoke("main")));
            Assert.True(await runtime.ReloadAsync(path));
            Assert.NotSame(original, runtime.ActiveGeneration);
            Assert.Equal("42", Show(runtime.Invoke("main")));
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    private static TsObjectValue Object(TsValue? value) => Assert.IsType<TsObjectValue>(value);
    private static void Field(TsObjectValue value, string name, string expected) =>
        Assert.Equal(expected, Show(value.Value.GetField(name)));

    private static byte[] Save(BytecodeModule module)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, module);
        return stream.ToArray();
    }

    private static BytecodeModule Copy(BytecodeModule module)
    {
        using var stream = new MemoryStream(Save(module));
        return BytecodeSerializer.Deserialize(stream);
    }

    private static string Show(TsValue? value) => value switch
    {
        TsArrayValue a => "[" + string.Join(",", Enumerable.Range(0, a.Value.Count).Select(i => Show(a.Value.Get(i)))) + "]",
        TsStringValue s => JsonSerializer.Serialize(s.Value),
        TsVoid => "undefined",
        TsNull => "null",
        TsBoolValue b => b.Value ? "true" : "false",
        _ => value?.ToString() ?? "<null>",
    };
}
