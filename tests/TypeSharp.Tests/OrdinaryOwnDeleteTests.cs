using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using TypeSharp.Hosting;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class OrdinaryOwnDeleteTests
{
    private static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "OrdinaryOwnDelete", name + ".ts");

    [Theory]
    // The outcomes intentionally include existing missing-read semantics (null).
    [InlineData("controls-clean", """[[true,false,2],[true,2,true,5],[true,false,0],3,8]""")]
    [InlineData("grouped", """[[true,true,true,false,true,true],[false,false,false],"rrkcrkrr"]""")]
    [InlineData("live-change", """[true,true,false,true,3,"CVT"]""")]
    [InlineData("mixed", """[[3,false,true,true,true,true,true,true,true,false],[false,false,4],"RACRBCRNRDCRRRLCSS"]""")]
    [InlineData("named-index-boolean", """[[true,true,true,false],[true,true,true,false]]""")]
    [InlineData("optional-nullish-control", """[true,true,true,true,"RRRR"]""")]
    [InlineData("optional", """[true,true,true,true,true,false,false,"RRRKCRR"]""")]
    [InlineData("own-dot", """[[true,true,false],[true,true,true,true],[false,false,false,true],[undefined,undefined,2]]""")]
    [InlineData("own-index", """[[true,true,false],[true,true,true,true],[false,false,false,true],[undefined,undefined,2]]""")]
    [InlineData("primitive-keys", """[[true,true,true,true,true,true,true,true,true],[false,false,false,false,false,false,false,false,false]]""")]
    [InlineData("r15-directed-native", """[[true,false,"F","X","F"],[true,true,true,true],"XX","X",[true,true,true,0]]""")]
    [InlineData("r15-directed-retry", """[[true,true,true,false,false],[false,true,true,3],"CCID"]""")]
    [InlineData("r15-directed-structured", """[true,true,true,true,true,true]""")]
    [InlineData("represented-errors", """["TypeError","sentinel","key","receiver",true,"RKTVRJXRZQ"]""")]
    [InlineData("represented-order", """[[true,true,true],[false,false,true],"RKCRKCVRKC"]""")]
    [InlineData("represented-primitives", """[[true,true,true,true],[false,false,false,false]]""")]
    [InlineData("typed-inferred", """[true,false,true]""")]
    public async Task DirectDeleteAndAdjacentRoles(string fixture, string expected)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture(fixture)).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
    }

    [Fact]
    public async Task StructuredOptionalAndDirectDeletesVerifyAndRoundTrip()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder()
            .AddSourceFile(Fixture("r15-directed-verified")).BuildAsync();
        var installed = runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!);
        var generator = Assert.Single(installed.Functions, f => f.IsGenerator);
        Assert.Equal(Opcodes.GStart, generator.Instructions[0]);
        var deletes = new List<byte>();
        for (int offset = 0; offset < generator.Instructions.Length; offset += OpcodeFormats.InstructionSize(generator.Instructions[offset]))
            if (generator.Instructions[offset] is Opcodes.DeleteOwnField or Opcodes.DeleteOwnIndex)
                deletes.Add(generator.Instructions[offset]);
        Assert.Equal(new byte[] { Opcodes.DeleteOwnField, Opcodes.DeleteOwnField, Opcodes.DeleteOwnField,
            Opcodes.DeleteOwnIndex, Opcodes.DeleteOwnIndex }, deletes.Order());
        var bytes = Save(installed);
        Assert.Equal(15, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)));
        using var stream = new MemoryStream(bytes);
        var image = BytecodeSerializer.Deserialize(stream);
        Assert.Equal(stream.Length, stream.Position);
        Assert.Equal(bytes, Save(image));
        var interpreter = new Interpreter();
        for (int i = 0; i < 2; i++)
            Assert.Equal("[true,true,true,true,true,true]", Show(interpreter.Execute(image, "main")));
    }

    [Fact]
    public async Task ForeignContextRetiredImageAndHostValuesCannotAcquireDeleteAdmission()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("lifecycle")).BuildAsync();
        var source = runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!);
        var vm = new Interpreter();
        using var current = vm.CreateContext();
        using var foreign = vm.CreateContext();
        var retired = Copy(source);
        var receiver = Object(vm.Execute(source, "makeReceiver", context: current));
        var key = Object(vm.Execute(source, "makeKey", context: current));
        var foreignReceiver = Object(vm.Execute(source, "makeReceiver", context: foreign));
        var foreignKey = Object(vm.Execute(source, "makeKey", context: foreign));
        var oldReceiver = Object(vm.Execute(retired, "makeReceiver", context: current));
        var oldKey = Object(vm.Execute(retired, "makeKey", context: current));
        var host = Object(TsValue.FromObject(vm.Heap.AllocateObject("Object")));
        host.Value.SetField("slot", TsValue.FromInt32(3));
        foreach (var ineligible in new[] { foreignReceiver, oldReceiver, host })
        {
            Assert.False(Deleted(vm, source, current, ineligible, key));
            Assert.False(Deleted(vm, source, current, ineligible, TsValue.FromString("slot")));
            Assert.Equal("3", Show(ineligible.Value.GetField("slot")));
            // The old named operation's missing result is false on these values.
            Assert.Equal("true", Show(vm.Execute(source, "removeNamed", [ineligible], current)));
            Assert.Equal("false", Show(vm.Execute(source, "removeNamed", [ineligible], current)));
        }
        foreach (var ineligible in new[] { foreignKey, oldKey, host })
            Assert.False(Deleted(vm, source, current, receiver, ineligible));
        Assert.Equal("3", Show(receiver.Value.GetField("slot")));
        Assert.Equal("0", Show(key.Value.GetField("count")));
        Assert.Equal("0", Show(foreignKey.Value.GetField("count")));
        Assert.Equal("0", Show(oldKey.Value.GetField("count")));
        Assert.True(Deleted(vm, source, current, receiver, key));
        Assert.Equal("undefined", Show(receiver.Value.GetField("slot")));
        Assert.Equal("1", Show(key.Value.GetField("count")));
    }

    [Fact]
    public async Task AbruptAndLimitedConversionsDoNotRemoveAndReleaseForRetry()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("lifecycle")).BuildAsync();
        var source = Copy(runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!));
        var limits = new VMRuntimeLimits();
        var vm = new Interpreter(limits);
        using var context = vm.CreateContext();
        var key = Object(vm.Execute(source, "makeKey", context: context));
        var receiver = Object(vm.Execute(source, "makeReceiver", context: context));
        key.Value.SetField("fail", TsValue.FromBool(true));
        Assert.Contains("hook", Assert.Throws<InvalidOperationException>(() => Deleted(vm, source, context, receiver, key)).Message);
        Assert.Equal("3", Show(receiver.Value.GetField("slot")));
        Assert.Equal("1", Show(key.Value.GetField("count")));
        Assert.Equal(0, context.PendingNativeStringBytes);
        key.Value.SetField("fail", TsValue.FromBool(false));

        limits.MaximumInstructions = context.InstructionCount + 4;
        Assert.Contains("Execution limit", Assert.Throws<InvalidOperationException>(() => Deleted(vm, source, context, receiver, key)).Message);
        limits.MaximumInstructions = long.MaxValue;
        limits.MaximumMemoryBytes = context.Heap.LogicalBytes + 32;
        Assert.Contains("Memory limit", Assert.Throws<InvalidOperationException>(() => Deleted(vm, source, context, receiver, key)).Message);
        limits.MaximumMemoryBytes = long.MaxValue;
        Assert.Equal("3", Show(receiver.Value.GetField("slot")));
        Assert.Equal("1", Show(key.Value.GetField("count")));
        Assert.Equal(0, context.PendingNativeStringBytes);

        Assert.True(Deleted(vm, source, context, receiver, key));
        Assert.Equal("undefined", Show(receiver.Value.GetField("slot")));
        Assert.Equal("2", Show(key.Value.GetField("count")));
        Assert.Equal(0, context.PendingNativeStringBytes);
        var numeric = Object(vm.Execute(source, "makeNumericKey", context: context));
        limits.MaximumMemoryBytes = context.Heap.LogicalBytes + 400;
        Assert.Contains("Memory limit", Assert.Throws<InvalidOperationException>(() => Deleted(vm, source, context, receiver, numeric)).Message);
        limits.MaximumMemoryBytes = long.MaxValue;
        Assert.Equal("5", Show(receiver.Value.GetField("5")));
        Assert.Equal("1", Show(numeric.Value.GetField("count")));
        Assert.Equal(0, context.PendingNativeStringBytes);
        Assert.True(Deleted(vm, source, context, receiver, numeric));
        Assert.Equal("undefined", Show(receiver.Value.GetField("5")));
        Assert.Equal("2", Show(numeric.Value.GetField("count")));
        Assert.Equal("2", Show(receiver.Value.GetField("keep")));
        Assert.Equal(0, context.PendingNativeStringBytes);
    }

    [Fact]
    public async Task CancelledReloadDoesNotReplacePublishedDeleteImage()
    {
        var directory = Directory.CreateTempSubdirectory("ts-r15-reload-");
        var path = Path.Combine(directory.FullName, "delete.ts");
        var source = await File.ReadAllTextAsync(Fixture("lifecycle"));
        await File.WriteAllTextAsync(path, source);
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).EnableHotReload()
            .ConfigureHotReload(options => options.DebounceInterval = TimeSpan.FromMinutes(1)).BuildAsync();
        var original = runtime.ActiveGeneration!;
        var retired = runtime.GetInstalledLinkedModule(original);
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        var oldReceiver = Object(vm.Execute(retired, "makeReceiver", context: context));
        var oldKey = Object(vm.Execute(retired, "makeKey", context: context));
        Assert.Equal("[true,false,2,1]", Show(runtime.Invoke("main")));
        await File.WriteAllTextAsync(path, source.Replace("keep: 2", "keep: 42", StringComparison.Ordinal));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runtime.ReloadAsync(path, new CancellationToken(canceled: true)));
        Assert.Same(original, runtime.ActiveGeneration);
        Assert.Equal("[true,false,2,1]", Show(runtime.Invoke("main")));
        Assert.True(await runtime.ReloadAsync(path));
        Assert.NotSame(original, runtime.ActiveGeneration);
        Assert.Equal("[true,false,42,1]", Show(runtime.Invoke("main")));
        var latest = runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!);
        var receiver = Object(vm.Execute(latest, "makeReceiver", context: context));
        var key = Object(vm.Execute(latest, "makeKey", context: context));
        Assert.False(Deleted(vm, latest, context, receiver, oldKey));
        Assert.False(Deleted(vm, latest, context, oldReceiver, key));
        Assert.Equal("0", Show(oldKey.Value.GetField("count")));
        Assert.Equal("0", Show(key.Value.GetField("count")));
        Assert.Equal("3", Show(receiver.Value.GetField("slot")));
        Assert.Equal("3", Show(oldReceiver.Value.GetField("slot")));
        Assert.True(Deleted(vm, latest, context, receiver, key));
    }

    [Fact]
    public async Task PrimitiveVMCarriersUseInvariantBoundedText()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("lifecycle")).BuildAsync();
        var image = runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!);
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        var receiver = Object(vm.Execute(image, "makeReceiver", context: context));
        (TsValue Key, string Text)[] rows =
        [
            (TsValue.FromFloat32(-0f), "0"), (TsValue.FromFloat32(1.5f), "1.5"),
            (TsValue.FromInt64(long.MinValue), "-9223372036854775808"),
            (TsValue.FromUInt64(ulong.MaxValue), "18446744073709551615"),
            (TsValue.FromDecimal(12.125m), "12.125"),
        ];
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            foreach (var (key, text) in rows)
            {
                receiver.Value.SetField(text, TsValue.FromInt32(9));
                Assert.True(Deleted(vm, image, context, receiver, key));
                Assert.Equal("undefined", Show(receiver.Value.GetField(text)));
            }
            Assert.Equal("2", Show(receiver.Value.GetField("keep")));
            Assert.Equal(0, context.PendingNativeStringBytes);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task ExpiredExecutionDoesNotInvokeDeleteHook()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("lifecycle")).BuildAsync();
        var image = runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!);
        var vm = new Interpreter(new VMRuntimeLimits { ExecutionTimeout = TimeSpan.FromSeconds(2) });
        using var context = vm.CreateContext();
        var receiver = Object(vm.Execute(image, "makeReceiver", context: context));
        var key = Object(vm.Execute(image, "makeKey", context: context));
        Assert.True(context.CancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(10)));
        Assert.ThrowsAny<OperationCanceledException>(() => Deleted(vm, image, context, receiver, key));
        Assert.Equal("3", Show(receiver.Value.GetField("slot")));
        Assert.Equal("0", Show(key.Value.GetField("count")));
        Assert.Equal(0, context.PendingNativeStringBytes);
    }

    [Fact]
    public async Task Utf16KeysRemainOrdinalThroughSerialization()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("new-utf16-delete")).BuildAsync();
        var image = Copy(runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!));
        Assert.Equal("[[true,true,true],[false,true,false,true]]",
            Show(new Interpreter().Execute(image, "newUtf16Delete")));
    }

    private static bool Deleted(Interpreter vm, BytecodeModule module, TypeSharp.VM.Interpreter.ExecutionContext ctx,
        TsObjectValue receiver, TsValue key) => Assert.IsType<TsBoolValue>(vm.Execute(module, "remove", [receiver, key], ctx)).Value;

    private static TsObjectValue Object(TsValue? value) => Assert.IsType<TsObjectValue>(value);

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
