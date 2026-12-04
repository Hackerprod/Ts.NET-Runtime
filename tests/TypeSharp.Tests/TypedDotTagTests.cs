using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text.Json;
using TypeSharp.Hosting;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class TypedDotTagTests
{
    private static string PathFor(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "TaggedTemplates", name + ".ts");

    [Theory]
    [InlineData("r13-dot-method-order", """[["box","x",3,"RST"],[],"RSTX"]""")]
    [InlineData("r13-getter-aliased-managed", """[["box","x",9,"GST"],"GST"]""")]
    [InlineData("r13-abrupt-identity", """[[true,false,"x",7],[false,true,"x",7],"TypeError","sub","getter","GSCGSCGSGXG"]""")]
    [InlineData("r13-collision", """[["managed","a",7,0,"M"],["managed","b",9,1,"MGM"],"TypeError","TypeError","MGMM"]""")]
    [InlineData("r13-generator-stack", """[["gen","x",3],"end"]""")]
    public async Task PhysicalSource(string name, string expected)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(PathFor(name)).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
    }

    // These three fixtures call a detached `x.method` tag, which runs with `this` undefined and reads `this.label`.
    // Their subject is the tag evaluation order (GSTSM / GHSM / GSM); the null `this.label` is incidental, so they
    // run with the lenient read option (RT-55 stage 3) and the strict behaviour is pinned separately below.
    [Theory]
    [InlineData("r13-access", """[[null,"x",7],["base","x",7],"GSTSM"]""")]
    [InlineData("r13-helper", """[[null,"x",7],"GHSM"]""")]
    [InlineData("r13-private-return", """[[null,"x",7],"GSM"]""")]
    public async Task PhysicalSourceDetachedThisLenient(string name, string expected)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(PathFor(name))
            .ThrowOnNullishMemberRead(false).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
    }

    [Theory]
    [InlineData("r13-access")]
    [InlineData("r13-helper")]
    [InlineData("r13-private-return")]
    public async Task DetachedTagReadsThisThrowsTypeError(string name)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(PathFor(name)).BuildAsync();
        var error = Assert.Throws<TypeSharpScriptException>(() => runtime.Invoke("main"));
        Assert.Equal("TypeError", error.ScriptClassName);
        Assert.Contains("Cannot read properties of undefined (reading 'label')", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LinkedCacheKeepsExactPrivateBodies(bool reverse)
    {
        const string a = "r13-mixed-a", b = "r13-mixed-b", u = "r13-utf16", legacy = "r12-erased-map-capture";
        const string expectedA = """[[true,"one","x",7],[true,"one","x",7],[true,"two","y",8]]""";
        const string expectedB = """[true,"private-two","z",5]""";
        const string expectedLegacy = """[["property",8,"RKSP"],["storage",9,"RKSPTAE"],"RKSPTAE"]""";
        var builder = new TypeSharpRuntimeBuilder();
        foreach (string name in (reverse ? new[] { b, a, u, legacy } : [a, b, legacy, u]))
            builder.AddSourceFile(PathFor(name));
        await using var runtime = await builder.BuildAsync();
        var active = runtime.ActiveGeneration!;
        var installed = runtime.GetInstalledLinkedModule(active);
        Assert.Equal(expectedA, Show(runtime.Invoke("mainA")));
        Assert.Equal(expectedB, Show(runtime.Invoke("mainB")));
        var first = Assert.IsType<TsArrayValue>(runtime.Invoke("utf"));
        CheckUnits(first);
        Assert.Same(first.Value, Assert.IsType<TsArrayValue>(runtime.Invoke("utf")).Value);
        Assert.Equal(2, installed.Functions.Count(f => f.Name.EndsWith("Switch::managed", StringComparison.Ordinal)));

        using var chained = new MemoryStream();
        foreach (var mod in active.Modules.Values)
            BytecodeSerializer.Serialize(chained, mod.Bytecode);
        long size = chained.Position;
        chained.Position = 0;
        var restored = new Dictionary<string, TsModule>();
        foreach (var (key, mod) in active.Modules)
        {
            long start = chained.Position;
            var image = BytecodeSerializer.Deserialize(chained);
            long end = chained.Position;
            using var repeat = new MemoryStream();
            BytecodeSerializer.Serialize(repeat, image);
            int version = BinaryPrimitives.ReadInt32LittleEndian(repeat.ToArray().AsSpan(4));
            Assert.Equal(mod.FilePath.EndsWith(legacy + ".ts", StringComparison.Ordinal) ? 12 : 13, version);
            Assert.Equal(chained.ToArray()[(int)start..(int)end], repeat.ToArray());
            restored[key] = new TsModule(mod.Name, mod.FilePath, image, active.Id + 1);
        }
        Assert.Equal(size, chained.Position);
        var warm = new RuntimeGeneration(active.Id + 1, restored);
        for (var repeat = 0; repeat < 2; ++repeat)
        {
            Assert.Equal(expectedA, Show(runtime.ExecuteWithGeneration(warm, "mainA", null)));
            Assert.Equal(expectedB, Show(runtime.ExecuteWithGeneration(warm, "mainB", null)));
            Assert.Equal(expectedLegacy, Show(runtime.ExecuteWithGeneration(warm, "main", null)));
        }
        var next = Assert.IsType<TsArrayValue>(runtime.ExecuteWithGeneration(warm, "utf", null));
        Assert.NotSame(first.Value, next.Value);
        CheckUnits(next);
        Assert.Same(next.Value, Assert.IsType<TsArrayValue>(runtime.ExecuteWithGeneration(warm, "utf", null)).Value);
        Assert.NotSame(installed, runtime.GetInstalledLinkedModule(warm));
    }

    [Fact]
    public async Task SameInterpreterSeparateContextsAndRetiredImageDoNotLendAuthority()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(PathFor("r13-realm")).BuildAsync();
        var vm = new Interpreter();
        using var first = vm.CreateContext();
        using var second = vm.CreateContext();
        var source = runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!);
        var (weak, saved, receiver) = Exercise(vm, source, first, second);
        for (int i = 0; i < 12 && weak.IsAlive; ++i)
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        }
        Assert.False(weak.IsAlive);
        Assert.Same(saved, receiver.Value.GetField("saved"));
        GC.KeepAlive(saved);
        GC.KeepAlive(first);
        GC.KeepAlive(second);
    }

    [Fact]
    public async Task CancelledReloadRetainsOldTemplateThenARealReloadPublishesNewPair()
    {
        var directory = Directory.CreateTempSubdirectory("ts-r13-reload-");
        var path = Path.Combine(directory.FullName, "r13-utf16.ts");
        var source = await File.ReadAllTextAsync(PathFor("r13-utf16"));
        await File.WriteAllTextAsync(path, source);
        try
        {
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).EnableHotReload()
                .ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(1)).BuildAsync();
            var original = runtime.ActiveGeneration;
            var first = Assert.IsType<TsArrayValue>(runtime.Invoke("utf"));
            await File.WriteAllTextAsync(path, source + "\n// fresh generation");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                runtime.ReloadAsync(path, new CancellationToken(canceled: true)));
            Assert.Same(original, runtime.ActiveGeneration);
            Assert.Same(first.Value, Assert.IsType<TsArrayValue>(runtime.Invoke("utf")).Value);
            Assert.True(await runtime.ReloadAsync(path));
            Assert.NotSame(original, runtime.ActiveGeneration);
            var next = Assert.IsType<TsArrayValue>(runtime.Invoke("utf"));
            Assert.NotSame(first.Value, next.Value);
            CheckUnits(first);
            CheckUnits(next);
            Assert.Same(next.Value, Assert.IsType<TsArrayValue>(runtime.Invoke("utf")).Value);
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    [Fact]
    public async Task LimitedExecutionBeforeTemplateAcquisitionCanRetry()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(PathFor("r13-utf16")).BuildAsync();
        var source = Copy(runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!));
        var limits = new VMRuntimeLimits { MaximumInstructions = 3 };
        var interpreter = new Interpreter(limits);
        Assert.Throws<InvalidOperationException>(() => interpreter.Execute(source, "utf"));
        Assert.Equal(0, interpreter.Heap.TemplateBytes);
        limits.MaximumInstructions = 1000;
        var result = Assert.IsType<TsArrayValue>(interpreter.Execute(source, "utf"));
        CheckUnits(result);
        Assert.True(interpreter.Heap.TemplateBytes > 0);
        Assert.Same(result.Value, Assert.IsType<TsArrayValue>(interpreter.Execute(source, "utf")).Value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Image, TsFunctionValue Token, TsObjectValue Receiver) Exercise(Interpreter vm,
        BytecodeModule source, TypeSharp.VM.Interpreter.ExecutionContext first, TypeSharp.VM.Interpreter.ExecutionContext second)
    {
        var old = Copy(source);
        var newer = Copy(source);
        var receiver = Assert.IsType<TsObjectValue>(vm.Execute(old, "make", context: first));
        Assert.Equal("""["instance","x"]""", Show(vm.Execute(old, "run", [receiver], first)));
        var saved = Assert.IsType<TsFunctionValue>(vm.Execute(old, "read", context: first));
        receiver.Value.SetField("saved", saved);
        Assert.Equal("""["instance","x"]""", Show(vm.Execute(old, "run", [receiver], first)));
        Assert.Equal("\"TypeError\"", Show(vm.Execute(old, "run", [receiver], second)));
        Assert.Equal("\"TypeError\"", Show(vm.Execute(newer, "run", [receiver], first)));
        var newReceiver = Assert.IsType<TsObjectValue>(vm.Execute(newer, "make", context: first));
        Assert.Equal("""["instance","x"]""", Show(vm.Execute(newer, "run", [newReceiver], first)));
        return (new WeakReference(old), saved, receiver);
    }

    private static BytecodeModule Copy(BytecodeModule module)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, module);
        stream.Position = 0;
        return BytecodeSerializer.Deserialize(stream);
    }

    private static void CheckUnits(TsArrayValue value)
    {
        string first = Assert.IsType<TsStringValue>(value.Value.Get(0)).Value;
        string second = Assert.IsType<TsStringValue>(value.Value.Get(1)).Value;
        Assert.Equal(new[] { '\ud83d', '\ude42', '\ud800', '|' }, first.ToCharArray());
        Assert.Equal(new[] { '\udc00' }, second.ToCharArray());
        var raw = Assert.IsType<TsArrayValue>(value.Value.TemplateRaw);
        Assert.Equal("🙂\\uD800|", Assert.IsType<TsStringValue>(raw.Value.Get(0)).Value);
        Assert.Equal("\\uDC00", Assert.IsType<TsStringValue>(raw.Value.Get(1)).Value);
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
