using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using TypeSharp.Hosting;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class OrdinaryInTests
{
    private static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "OrdinaryIn", name + ".ts");

    [Theory]
    [InlineData("number-literal", "[true,false]")]
    [InlineData("primitives-f64", "[true,false,true,true,true,true,true,true,true,true,true]")]
    [InlineData("represented-order", """[true,true,false,true,true,"KRCKRCVKRC"]""")]
    [InlineData("represented-throws", """["TypeError","sentinel","left","right","KRTVJRXLJF"]""")]
    [InlineData("source-order", """[true,"LABDC"]""")]
    [InlineData("dynamic-quoted", "[true,false,false,true,true,false]")]
    [InlineData("textual-forms", "[true,true,true,false,9]")]
    [InlineData("hook-relookup", """[true,true,"TNX"]""")]
    [InlineData("receiver-constructor", """["TypeError","The \u0027in\u0027 operator requires a live ordinary object literal receiver","OO"]""")]
    [InlineData("unrepresented-key", """["TypeError",""]""")]
    [InlineData("simple-generator", """[true,"R",true,"RL",false,"RLS",2,true]""")]
    [InlineData("legacy-numeric-own", "[false,true,true]")]
    [InlineData("prototype-misses", """["TypeError","TypeError","TypeError","TypeError","TypeError","TypeError","TypeError","TypeError","TypeError","TypeError","TypeError","TypeError",false,false,true,true,true]""")]
    [InlineData("contextual-shorthand-single", "true")]
    [InlineData("contextual-shorthand-dynamic", "[true,true,false]")]
    [InlineData("contextual-shorthand-members", "[true,true,true,true,true,true,true]")]
    [InlineData("contextual-shorthand-legacy", "[true,true,3]")]
    [InlineData("shorthand-contextual-row", "28")]
    [InlineData("shorthand-contextual-legacy-row", "[true,true,true,true,true,true,true,true]")]
    [InlineData("explicit-reserved-data", "true")]
    [InlineData("empty-and-unicode", "[false,true,true,false]")]
    [InlineData("valid-delimiters", "[true,true,true,false,false]")]
    [InlineData("shorthand-reserved-legacy", "true")]
    [InlineData("recovery-missing-comma-legacy", "true")]
    [InlineData("recovery-missing-comma-keyword-legacy", "true")]
    public async Task SourceAdmissionAndMembership(string fixture, string expected)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture(fixture)).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
    }

    [Theory]
    [InlineData("array-rhs-boundary")]
    [InlineData("asserted-rhs")]
    [InlineData("computed-rhs-boundary")]
    [InlineData("dynamic-unquoted")]
    [InlineData("dynamic-unquoted-upper")]
    [InlineData("dynamic-unquoted-int")]
    [InlineData("nonliteral-boundary")]
    [InlineData("primitive-rhs-boundary")]
    [InlineData("prototype-initializer-boundary")]
    [InlineData("quoted-proto")]
    [InlineData("spread-rhs-boundary")]
    [InlineData("recovery-missing-comma-quoted")]
    [InlineData("recovery-missing-comma-keyword")]
    [InlineData("shorthand-proto")]
    [InlineData("shorthand-quoted-recovery")]
    [InlineData("shorthand-recovery")]
    [InlineData("shorthand-reserved")]
    public async Task OtherDynamicReceiversKeepTheLegacyDiagnostic(string fixture)
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture(fixture)).BuildAsync();
        });
        Assert.Contains("TS4001", error.Message);
        Assert.Contains("The 'in' operator currently requires a string literal property name", error.Message);
    }

    [Fact]
    public async Task UncaughtPrototypeOnlyMissRaisesTheScopedDiagnostic()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("prototype-boundary")).BuildAsync();
        Assert.Contains("The 'in' operator does not support inherited Object.prototype properties",
            Assert.Throws<InvalidOperationException>(() => runtime.Invoke("main")).Message);
    }

    [Fact]
    public async Task OriginalIntegerFixtureStillFailsBeforeMembership()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("primitives")).BuildAsync();
        Assert.Contains("Division by zero", Assert.Throws<InvalidOperationException>(() => runtime.Invoke("main")).Message);
    }

    [Fact]
    public async Task StructuredGeneratorKeepsBothOpcodeLanesAndPhaseOrderAcrossCache()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("structured-in")).BuildAsync();
        const string expected = """[true,"ABC",true,"ABCS",false,"ABCSDEC","TypeError","ABCSDECFGC",true,"ABCSDECFGCHIC",true]""";
        Assert.Equal(expected, Show(runtime.Invoke("main")));
        var installed = runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!);
        var generator = Assert.Single(installed.Functions, f => f.IsGenerator);
        Assert.Equal(Opcodes.GStart, generator.Instructions[0]);
        var decoded = new List<byte>();
        for (int at = 0; at < generator.Instructions.Length; at += OpcodeFormats.InstructionSize(generator.Instructions[at]))
            decoded.Add(generator.Instructions[at]);
        Assert.Equal(4, decoded.Count(x => x == Opcodes.HasOrdinaryIn));
        Assert.Single(decoded, x => x == Opcodes.HasFieldLiteral);
        Assert.Equal(1, OpcodeFormats.InstructionSize(Opcodes.HasOrdinaryIn));
        Assert.Equal(5, OpcodeFormats.InstructionSize(Opcodes.HasFieldLiteral));

        byte[] cache = Save(installed);
        Assert.Equal(16, BinaryPrimitives.ReadInt32LittleEndian(cache.AsSpan(4)));
        Assert.Equal(10, BinaryPrimitives.ReadInt32LittleEndian(cache.AsSpan(8)));
        Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(cache.AsSpan(12)));
        using var input = new MemoryStream(cache);
        var restored = BytecodeSerializer.Deserialize(input);
        Assert.Equal(input.Length, input.Position);
        Assert.Equal(cache, Save(restored));
        var vm = new Interpreter();
        for (int i = 0; i < 2; i++)
            Assert.Equal(expected, Show(vm.Execute(restored, "main")));
    }

    [Fact]
    public async Task OnlyLiveOrdinaryKeysAreConvertedAfterReload()
    {
        var directory = Directory.CreateTempSubdirectory("ts-r16-reload-");
        var path = Path.Combine(directory.FullName, "membership.ts");
        var source = await File.ReadAllTextAsync(Fixture("live-in"));
        await File.WriteAllTextAsync(path, source);
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).EnableHotReload()
            .ConfigureHotReload(options => options.DebounceInterval = TimeSpan.FromMinutes(1)).BuildAsync();
        var original = runtime.ActiveGeneration!;
        var retired = runtime.GetInstalledLinkedModule(original);
        var vm = new Interpreter();
        using var current = vm.CreateContext();
        using var foreign = vm.CreateContext();
        var oldKey = Assert.IsType<TsObjectValue>(vm.Execute(retired, "makeKey", context: current));
        await File.WriteAllTextAsync(path, source + "\nexport function revision(): number { return 2; }\n");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runtime.ReloadAsync(path, new CancellationToken(canceled: true)));
        Assert.Same(original, runtime.ActiveGeneration);
        Assert.True(await runtime.ReloadAsync(path));
        Assert.NotSame(original, runtime.ActiveGeneration);
        var latest = runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!);
        var otherKey = Assert.IsType<TsObjectValue>(vm.Execute(latest, "makeKey", context: foreign));
        var liveKey = Assert.IsType<TsObjectValue>(vm.Execute(latest, "makeKey", context: current));
        var host = TsValue.FromObject(vm.Heap.AllocateObject("Object"));
        foreach (var rejected in new[] { oldKey, otherKey, host })
            Assert.Contains("requires a represented property key",
                Assert.Throws<InvalidOperationException>(() => vm.Execute(latest, "query", [rejected], current)).Message);
        Assert.Equal("0", Show(oldKey.Value.GetField("count")));
        Assert.Equal("0", Show(otherKey.Value.GetField("count")));
        Assert.Equal("true", Show(vm.Execute(latest, "query", [liveKey], current)));
        Assert.Equal("1", Show(liveKey.Value.GetField("count")));
        Assert.Equal(0, current.PendingNativeStringBytes);
    }

    [Fact]
    public async Task ConversionAbortsReleaseBudgetAndDoNotPoisonRetry()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("live-in")).BuildAsync();
        var module = runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!);
        var limits = new VMRuntimeLimits();
        var vm = new Interpreter(limits);
        using var context = vm.CreateContext();
        var key = Assert.IsType<TsObjectValue>(vm.Execute(module, "makeKey", context: context));
        key.Value.SetField("fail", TsValue.FromBool(true));
        Assert.Contains("hook", Assert.Throws<InvalidOperationException>(() => vm.Execute(module, "query", [key], context)).Message);
        Assert.Equal(0, context.PendingNativeStringBytes);
        key.Value.SetField("fail", TsValue.FromBool(false));

        limits.MaximumInstructions = context.InstructionCount + 2;
        Assert.Contains("Execution limit", Assert.Throws<InvalidOperationException>(() => vm.Execute(module, "query", [key], context)).Message);
        limits.MaximumInstructions = long.MaxValue;
        limits.MaximumMemoryBytes = context.Heap.LogicalBytes + 32;
        Assert.Contains("Memory limit", Assert.Throws<InvalidOperationException>(() => vm.Execute(module, "query", [key], context)).Message);
        limits.MaximumMemoryBytes = long.MaxValue;
        Assert.Equal(0, context.PendingNativeStringBytes);
        Assert.Equal("true", Show(vm.Execute(module, "query", [key], context)));
        Assert.Equal(0, context.PendingNativeStringBytes);

        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            foreach (var scalar in new[] { TsValue.FromFloat32(-0f), TsValue.FromInt64(long.MinValue),
                TsValue.FromUInt64(ulong.MaxValue), TsValue.FromDecimal(12.125m) })
                Assert.Equal("true", Show(vm.Execute(module, "query", [scalar], context)));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public async Task ExpirationDoesNotInvokeKeyHook()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("live-in")).BuildAsync();
        var module = runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!);
        var vm = new Interpreter(new VMRuntimeLimits { ExecutionTimeout = TimeSpan.FromSeconds(2) });
        using var context = vm.CreateContext();
        var key = Assert.IsType<TsObjectValue>(vm.Execute(module, "makeKey", context: context));
        Assert.True(context.CancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(10)));
        Assert.ThrowsAny<OperationCanceledException>(() => vm.Execute(module, "query", [key], context));
        Assert.Equal("0", Show(key.Value.GetField("count")));
        Assert.Equal(0, context.PendingNativeStringBytes);
    }

    [Theory]
    [InlineData("recovery-missing-comma-identifier", "Expected Comma, got Identifier 'b'")]
    [InlineData("shorthand-unaccepted-contextual", "Expected identifier, got ReadonlyKeyword")]
    public async Task ExistingParserDiagnosticsStillWin(string fixture, string expected)
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture(fixture)).BuildAsync();
        });
        Assert.Contains(expected, error.Message);
        Assert.DoesNotContain("TS4001", error.Message);
    }

    [Theory]
    [InlineData("unicode-portable-rhs", 16, "[true,true,false,false,false,false,false,false,true]", "[true,true,false,false,false,false,false,false,true]")]
    [InlineData("unpaired-dynamic", 16, "[true,false,false]", "[true,true,true]")]
    [InlineData("unicode-unpaired-rhs-runtime-key", 16, "[true,false,false]", "[false,false,true]")]
    [InlineData("unpaired-legacy", 2, "[true,false,false]", "[true,true,true]")]
    public async Task OrdinalKeysAndHistoricalSurrogatePersistence(string fixture, int version, string cold, string warm)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture(fixture)).BuildAsync();
        Assert.Equal(cold, Show(runtime.Invoke("main")));
        byte[] cache = Save(runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!));
        Assert.Equal(version, BinaryPrimitives.ReadInt32LittleEndian(cache.AsSpan(4)));
        using var input = new MemoryStream(cache);
        var restored = BytecodeSerializer.Deserialize(input);
        Assert.Equal(input.Length, input.Position);
        Assert.Equal(cache, Save(restored));
        var vm = new Interpreter();
        for (int i = 0; i < 2; i++)
            Assert.Equal(warm, Show(vm.Execute(restored, "main")));
    }

    private static byte[] Save(BytecodeModule module)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, module);
        return stream.ToArray();
    }

    private static string Show(TsValue? value) => value switch
    {
        TsArrayValue a => "[" + string.Join(",", Enumerable.Range(0, a.Value.Count).Select(i => Show(a.Value.Get(i)))) + "]",
        TsStringValue s => JsonSerializer.Serialize(s.Value),
        TsBoolValue b => b.Value ? "true" : "false",
        _ => value?.ToString() ?? "<null>",
    };
}
