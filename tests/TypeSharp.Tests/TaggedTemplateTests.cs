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

public sealed class TaggedTemplateTests
{
    private static string PathFor(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "TaggedTemplates", name + ".ts");

    [Theory]
    [InlineData("native", "1", @"\n7:\t\${escaped}\`\\")]
    [InlineData("receiver-dot", "0", """["this","\\n",4,6,"RABT"]""")]
    [InlineData("invalid", "0", """[3,"good","undefined",true,"tail","\\unicode",1]""")]
    [InlineData("identity", "0", """[[false,false],[true,true],[false,false],[true,true]]""")]
    [InlineData("mutation", "0", """["TypeError","TypeError","keep","keep"]""")]
    [InlineData("noncall", "0", """["S","TypeError"]""")]
    [InlineData("context", "0", """["before","between","after","}","nested4"]""")]
    [InlineData("optional-group", "1", "foo")]
    [InlineData("ordinary-captured", "0", """["a\\n9b","c8d",true]""")]
    [InlineData("slash", "0", """["x",4,true]""")]
    [InlineData("callee-capture-typed", "1", "a:7b:8")]
    [InlineData("capture-receiver", "1", "v3:4")]
    [InlineData("nullish-class-reference", "1", "RTypeError")]
    [InlineData("abrupt-reference", "0", """["R",true]""")]
    [InlineData("abrupt-substitution", "0", """["RA",true]""")]
    [InlineData("shadow", "0", """["own:x\n3","x\\n4"]""")]
    [InlineData("frozen-mutators", "0", """[true,"p",true,true,true,3,"b","z"]""")]
    [InlineData("ordinary-and-type", "0", """["A","aaB","outerinner7"]""")]
    [InlineData("utf16-physical", "0", """[[97,10,98,10,99,10,100,8232,101,8233,102,103,104,13,0],[97,10,98,10,99,10,100,8232,101,8233,102,92,10,103,92,8232,104,92,114,92,48]]""")]
    [InlineData("utf16", "0", """[[55357,56832,55296,88,56320,55357,56832,13],[55357,56832,92,117,68,56,48,48,88,92,117,68,67,48,48,92,117,123,49,70,54,48,48,125,92,114]]""")]
    [InlineData("nullish-index-reference", "1", "KTypeError")]
    [InlineData("frozen-abrupt-sort", "0", """[true,"b","a","a"]""")]
    [InlineData("plain-native-negative", "0", """["TypeError","x1y"]""")]
    public async Task SamePhysicalSource(string file, string text, string expected)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(PathFor(file)).BuildAsync();
        var value = runtime.Invoke("main");
        Assert.Equal(expected, text == "1" ? Assert.IsType<TsStringValue>(value).Value : Show(value));
    }

    [Theory]
    [InlineData("invalid-dead", "Invalid escape in untagged template literal")]
    [InlineData("invalid-plain", "Invalid escape in untagged template literal")]
    [InlineData("optional-continuation", "ungrouped optional chain")]
    [InlineData("bad-sub", "Argument 2")]
    [InlineData("bad-result", "Cannot return 'string'")]
    public async Task DiagnosticsFromPhysicalSource(string file, string expected)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new TypeSharpRuntimeBuilder().AddSourceFile(PathFor(file)).BuildAsync());
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public async Task InstalledLinkedAndDeserializedImagesKeepExactSeparatePairs()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(PathFor("image"))
            .AddSourceFile(PathFor("linked-companion")).BuildAsync();
        var generation = runtime.ActiveGeneration!;
        var cold = Pair(runtime.Invoke("main"));
        var coldInstalled = runtime.GetInstalledLinkedModule(generation);
        Assert.Same(coldInstalled, runtime.GetInstalledLinkedModule(generation));
        Assert.StartsWith("generation-", coldInstalled.Name);
        Assert.Contains(coldInstalled.Functions, f => f.Name != "tag" && f.Name.EndsWith("tag", StringComparison.Ordinal));
        AssertPairSame(cold, Pair(runtime.Invoke("main")));
        AssertPairDifferent(cold, Pair(runtime.Invoke("other")));
        AssertPairDifferent(cold, Pair(runtime.Invoke("companion")));
        var two = Pair(runtime.Invoke("two"));
        AssertPairDifferent(Pair(two.Value.Get(0)), Pair(two.Value.Get(1)));
        AssertUnits(cold);

        var roundTripped = Warm(coldInstalled);
        var newRealm = new Interpreter();
        var warm = Pair(newRealm.Execute(roundTripped, "main"));
        AssertUnits(warm);
        AssertPairSame(warm, Pair(newRealm.Execute(roundTripped, "main")));
        AssertPairDifferent(cold, warm);
        AssertPairDifferent(warm, Pair(new Interpreter().Execute(roundTripped, "main")));
        AssertPairDifferent(warm, Pair(newRealm.Execute(Warm(coldInstalled), "main")));

        // A real stock-format install path is unavailable in the source builder;
        // create a generation from genuinely deserialized standalone module bytes,
        // then use Hosting's ordinary generation linking and invocation route.
        var warmedModules = generation.Modules.ToDictionary(kv => kv.Key, kv => new TsModule(
            kv.Value.Name, kv.Value.FilePath, Warm(kv.Value.Bytecode), generation.Id + 1));
        var installedWarm = new RuntimeGeneration(generation.Id + 1, warmedModules);
        var restored = Pair(runtime.ExecuteWithGeneration(installedWarm, "main", null));
        AssertUnits(restored);
        AssertPairDifferent(cold, restored);
        AssertPairSame(restored, Pair(runtime.ExecuteWithGeneration(installedWarm, "main", null)));
        Assert.NotSame(coldInstalled, runtime.GetInstalledLinkedModule(installedWarm));
    }

    [Fact]
    public async Task GenuineReloadKeepsOldPairAliveButDoesNotReuseItsSite()
    {
        var directory = Directory.CreateTempSubdirectory("ts-template-reload-");
        try
        {
            var source = Path.Combine(directory.FullName, "image.ts");
            string physical = await File.ReadAllTextAsync(PathFor("image"));
            await File.WriteAllTextAsync(source, physical);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(source).EnableHotReload()
                .ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(1)).BuildAsync();
            var old = Pair(runtime.Invoke("main"));
            var oldGeneration = runtime.ActiveGeneration!.Id;
            await File.WriteAllTextAsync(source, physical + "\n// new image");
            Assert.True(await runtime.ReloadAsync(source));
            Assert.NotEqual(oldGeneration, runtime.ActiveGeneration!.Id);
            var replacement = Pair(runtime.Invoke("main"));
            AssertPairDifferent(old, replacement);
            AssertPairSame(replacement, Pair(runtime.Invoke("main")));
            AssertUnits(old);
            AssertUnits(replacement);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task OrdinaryTemplateLoneSurrogatesRoundTripWithoutArrayBrand()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(PathFor("ordinary-surrogate")).BuildAsync();
        const string expected = "[1,55296,56320]";
        Assert.Equal(expected, Show(runtime.Invoke("main")));
        var image = Assert.Single(runtime.ActiveGeneration!.Modules).Value.Bytecode;
        Assert.Equal(expected, Show(new Interpreter().Execute(Warm(image), "main")));
    }

    [Fact]
    public async Task DescriptorAuthoringRejectsJustBeyondEachCapWithoutPublishing()
    {
        var directory = Directory.CreateTempSubdirectory("ts-template-caps-");
        try
        {
            var source = Path.Combine(directory.FullName, "caps.ts");
            const string prefix = "export function main(): string { return String.raw`";
            const string suffix = "`; }";
            const int maxUnitsPerRawAndCooked = 524_288;
            await File.WriteAllTextAsync(source, prefix + new string('x', maxUnitsPerRawAndCooked) + suffix);
            await using (var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(source).BuildAsync())
                Assert.Equal(maxUnitsPerRawAndCooked, Assert.IsType<TsStringValue>(runtime.Invoke("main")).Value.Length);
            await File.WriteAllTextAsync(source, prefix + new string('x', maxUnitsPerRawAndCooked + 1) + suffix);
            var unitError = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await new TypeSharpRuntimeBuilder().AddSourceFile(source).BuildAsync());
            Assert.Contains("Template code unit limit", unitError.Message);
            await File.WriteAllTextAsync(source, prefix + string.Concat(Enumerable.Repeat("${0}", 65_536)) + suffix);
            var slotError = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await new TypeSharpRuntimeBuilder().AddSourceFile(source).BuildAsync());
            Assert.Contains("Template slot limit", slotError.Message);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task ImageCanCollectWhileArrayAndAccountingSurvive()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(PathFor("image")).BuildAsync();
        var vm = new Interpreter();
        var (weak, pair) = ExecuteEphemeral(vm, runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!));
        for (int attempts = 0; attempts < 12 && weak.IsAlive; attempts++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Assert.False(weak.IsAlive);
        AssertUnits(pair);
        using var context = vm.CreateContext();
        Assert.True(vm.Heap.TemplateBytes > 0);
        GC.KeepAlive(pair);
        GC.KeepAlive(vm);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Weak, TsArrayValue Pair) ExecuteEphemeral(Interpreter vm, BytecodeModule installed)
    {
        var fresh = Warm(installed);
        return (new WeakReference(fresh), Pair(vm.Execute(fresh, "main")));
    }

    [Fact]
    public async Task FirstUseAbortsRollBackButPostPublicationAbruptPreservesIdentity()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(PathFor("abrupt-retry")).BuildAsync();
        var image = runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!);
        var limits = new VMRuntimeLimits { MaximumMemoryBytes = 16_384, MaximumInstructions = 4 };
        var vm = new Interpreter(limits);
        TsValue[] yes = [new TsBoolValue(true)], no = [new TsBoolValue(false)];
        var before = vm.Heap.TemplateBytes;
        var instructions = Assert.Throws<InvalidOperationException>(() => vm.Execute(image, "main", no));
        Assert.Contains("Execution limit", instructions.Message);
        Assert.Equal(before, vm.Heap.TemplateBytes);

        limits.MaximumInstructions = 1000;
        limits.MaximumMemoryBytes = 10;
        var memory = Assert.Throws<InvalidOperationException>(() => vm.Execute(image, "main", no));
        Assert.Contains("Memory limit", memory.Message);
        Assert.Equal(before, vm.Heap.TemplateBytes);

        limits.MaximumMemoryBytes = 16_384;
        limits.ExecutionTimeout = TimeSpan.Zero;
        using (var expired = vm.CreateContext())
        {
            Assert.True(expired.CancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)));
            Assert.ThrowsAny<OperationCanceledException>(() => vm.Execute(image, "main", no, expired));
        }
        Assert.Equal(before, vm.Heap.TemplateBytes);

        limits.ExecutionTimeout = TimeSpan.FromSeconds(30);
        Assert.Equal("stop", Assert.IsType<TsStringValue>(vm.Execute(image, "main", yes)).Value);
        var committed = vm.Heap.TemplateBytes;
        Assert.True(committed > before);
        using (var reset = vm.CreateContext()) Assert.Equal(committed, vm.Heap.LogicalBytes);
        var result = Pair(vm.Execute(image, "main", no));
        Assert.Equal(committed, vm.Heap.TemplateBytes);
        AssertPairSame(result, Pair(vm.Execute(image, "main", no)));
        Assert.Equal(committed, vm.Heap.TemplateBytes);
    }

    private static BytecodeModule Warm(BytecodeModule module)
    {
        using var cache = new MemoryStream();
        BytecodeSerializer.Serialize(cache, module);
        // The module's own feature version, past the outermost RT-55 stage 3b receiver-guard marker (21), if any.
        var image = cache.ToArray();
        int leading = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(4));
        if (leading == 21) leading = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(8));
        Assert.Equal(11, leading);
        cache.Position = 0;
        return BytecodeSerializer.Deserialize(cache);
    }

    private static TsArrayValue Pair(TsValue? value) => Assert.IsType<TsArrayValue>(value);
    private static TsArrayValue Raw(TsArrayValue value) => Assert.IsType<TsArrayValue>(value.Value.TemplateRaw);
    private static void AssertPairSame(TsArrayValue a, TsArrayValue b)
    {
        Assert.Same(a.Value, b.Value);
        Assert.Same(Raw(a).Value, Raw(b).Value);
    }

    private static void AssertPairDifferent(TsArrayValue a, TsArrayValue b)
    {
        Assert.NotSame(a.Value, b.Value);
        Assert.NotSame(Raw(a).Value, Raw(b).Value);
    }

    private static void AssertUnits(TsArrayValue value)
    {
        Assert.Equal(new[] { 0xD83D, 0xDE42, 0xD800 }, Units(value.Value.Get(0)));
        Assert.Equal(new[] { 0xDC00 }, Units(value.Value.Get(1)));
        Assert.Equal(new[] { 0xD83D, 0xDE42, 92, 117, 68, 56, 48, 48 }, Units(Raw(value).Value.Get(0)));
        Assert.Equal(new[] { 92, 117, 68, 67, 48, 48 }, Units(Raw(value).Value.Get(1)));
        static IEnumerable<int> Units(TsValue value) => Assert.IsType<TsStringValue>(value).Value.Select(c => (int)c);
    }

    private static string Show(TsValue? value) => value switch
    {
        TsArrayValue array => "[" + string.Join(",", Enumerable.Range(0, array.Value.Count).Select(i => Show(array.Value.Get(i)))) + "]",
        TsStringValue text => JsonSerializer.Serialize(text.Value),
        TsBoolValue b => b.Value ? "true" : "false",
        TsVoid => "undefined",
        TsNull => "null",
        _ => value?.ToString() ?? "<null>"
    };
}
