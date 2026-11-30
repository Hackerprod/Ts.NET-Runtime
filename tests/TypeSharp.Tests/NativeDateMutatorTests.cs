using System.Globalization;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using TypeSharp.Hosting;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class NativeDateMutatorTests
{
    private static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "NativeDateMutators", name + ".ts");

    // Exact source-level ordinary comparisons, including every individual
    // setter's stored result. Node v24.22.3 is the independent comparison.
    [Theory]
    [InlineData("direct-setTime", """[1,1,"1970-01-01T00:00:00.001Z"]""")]
    [InlineData("direct-setUTCFullYear", """[-62130488154994,-62130488154994,"0001-03-01T03:04:05.006Z"]""")]
    [InlineData("direct-setUTCMonth", """[951793445006,951793445006,"2000-02-29T03:04:05.006Z"]""")]
    [InlineData("direct-setUTCDate", """[949374245006,949374245006,"2000-02-01T03:04:05.006Z"]""")]
    [InlineData("direct-setUTCHours", """[951786245006,951786245006,"2000-02-29T01:04:05.006Z"]""")]
    [InlineData("direct-setUTCMinutes", """[951793265006,951793265006,"2000-02-29T03:01:05.006Z"]""")]
    [InlineData("direct-setUTCSeconds", """[951793441006,951793441006,"2000-02-29T03:04:01.006Z"]""")]
    [InlineData("direct-setUTCMilliseconds", """[951793445001,951793445001,"2000-02-29T03:04:05.001Z"]""")]
    [InlineData("typed", """[2,951782400002,954288000002,951782400002,951868862003,951868744003,951868801003,951868800996,"2000-03-01T00:00:00.996Z"]""")]
    [InlineData("selection", """[12,53,12,54,12,"ASAS",true,true,"TypeErrorTypeError",""]""")]
    [InlineData("members", """[3004,3004,1,"TypeError",6,7,34]""")]
    [InlineData("shadow-this", """[1001,1002,1003,1004,5,6,6,"OOOXO","TypeError"]""")]
    [InlineData("conversion", """["1234ABC",NaN,20,150,42,NaN,9,7,7]""")]
    [InlineData("consumers", """[8,"[\"1970-01-01T00:00:00.008Z\"]",12345,12345,"[\"1970-01-01T00:00:12.345Z\"]",8,12345,12345,NaN,"[null]","RangeError","function"]""")]
    [InlineData("branching", """[true,50,7,98,7,98,undefined,"TypeError","TypeError",[105,10,106,11],true,0,0,50,"RXRARKXRKAAA"]""")]
    [InlineData("utc-invalid", """[NaN,NaN,NaN,NaN,NaN,NaN,-62167219200000,"0000-01-01T00:00:00.000Z",NaN,NaN,-8640000000000000,"-271821-04-20T00:00:00.000Z",-1,-1,NaN,NaN]""")]
    [InlineData("utc-number-inputs", """[[1,16,0,0,1,7,8640000000000000,"+275760-09-13T00:00:00.000Z",NaN,NaN],"TypeError"]""")]
    [InlineData("calendar-roll", """[[-74784816000001,"-000400-02-29T23:59:59.999Z"],[-74824214400001,"-000402-11-30T23:59:59.999Z"],[-74824297259999,"-000402-11-30T00:59:00.001Z"],[0,0],[-8640000000000000,"-271821-04-20T00:00:00.000Z",NaN],[8640000000000000,"+275760-09-13T00:00:00.000Z",NaN],[NaN,NaN,NaN],[7,7],[7,7]]""")]
    [InlineData("nominal-name-neighbor", "[22,23]")]
    [InlineData("coexistence", "[22,23,[8,8]]")]
    public async Task DateMutators_MatchRepresentedScriptSemantics(string name, string expected)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture(name)).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
    }

    // ECMA-262 2026 21.4.4.27–34: the entry snapshot precedes coercion.
    // Pinned Node observations are not the oracle for the reentry rows.
    // The civil seeds/rounding cases additionally assert the explicit
    // boundary-intersecting-month policy and staged binary64 contract.
    [Theory]
    [InlineData("invalid-order", """["ABABC",NaN,777,12,777]""")]
    [InlineData("phase-identity", """[2001,77,"EAB",true]""")]
    [InlineData("utc-arg-boundaries", """[NaN,NaN,1001,1001,NaN,NaN,"ABABC"]""")]
    [InlineData("utc-reentry", """[["setUTCFullYear",-62132784344984,"0001-02-02T13:14:15.016Z"],["setUTCMonth",949497255016,"2000-02-02T13:14:15.016Z"],["setUTCDate",949410855016,"2000-02-01T13:14:15.016Z"],["setUTCHours",949454055016,"2000-02-02T01:14:15.016Z"],["setUTCMinutes",949496475016,"2000-02-02T13:01:15.016Z"],["setUTCSeconds",949497241016,"2000-02-02T13:14:01.016Z"],["setUTCMilliseconds",949497255001,"2000-02-02T13:14:15.001Z"]]""")]
    [InlineData("reentry", """[["setUTCFullYear",-62104060800000,-62104060800000,-62104060800000,-62104060800000,"ordinary marker",777],["setUTCMonth",5097600000,5097600000,NaN,981173106007,"ordinary marker",777],["setUTCDate",86400000,86400000,NaN,981173106007,"ordinary marker",777],["setUTCHours",7200000,7200000,NaN,981173106007,"ordinary marker",777],["setUTCMinutes",120000,120000,NaN,981173106007,"ordinary marker",777],["setUTCSeconds",2000,2000,NaN,981173106007,"ordinary marker",777],["setUTCMilliseconds",2,2,NaN,981173106007,"ordinary marker",777],["setTime",2,2,2,2,"ordinary marker",777]]""")]
    [InlineData("arithmetic", "[7,7,NaN,NaN]")]
    [InlineData("arity-and-rounding", """[3101,NaN,NaN,-1,5,NaN,NaN,-62156764800000,-62156764800000,"EEEC"]""")]
    [InlineData("civil-edge", """[[-8640000000000000,-8639999999999999,NaN,-8640000000000000,-8639999913600000,NaN,-8640000000000000,-8639999913600000,NaN,-8640000000000000,-8639999913600000,NaN],[8640000000000000,8639999999999999,NaN,8640000000000000,8639999913600000,NaN,8640000000000000,8639999913600000,NaN,8640000000000000,8639999913600000,NaN],NaN,NaN]""")]
    public async Task DateMutators_UseEntrySnapshotAndStagedArithmetic(string name, string expected)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture(name)).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
    }

    [Theory]
    [InlineData("legacy-carrier", """[22,23,"4"]""")]
    [InlineData("lexical-supported", "[15,[705,706,42],15]")]
    [InlineData("raw-key-fence", """[undefined,"TypeError",5,99]""")]
    public async Task DateMutators_PreserveLegacyLanes(string name, string expected)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture(name)).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
    }

    [Theory]
    [InlineData("import-run", "[22,23,24,32,0]")]
    [InlineData("import-alias", """[21,22,9,9,1,"TypeErrorTypeError"]""")]
    public async Task DateMutators_KeepImportedLexicalDateOrdinary(string name, string expected)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder()
            .AddSourceFile(Fixture(name)).AddSourceFile(Fixture("import-decl")).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
        var image = RoundTrip(runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!));
        var interpreter = new TypeSharp.VM.Interpreter.Interpreter();
        Assert.Equal(expected, Show(interpreter.Execute(image, "main")));
    }

    [Fact]
    public async Task DateMutators_AreNotStaticMembers()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("static-fence")).BuildAsync());
        Assert.Contains("No member 'setTime'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DateMutators_ClipToPositiveZero()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("native-zero")).BuildAsync();
        var result = Assert.IsType<TsArrayValue>(runtime.Invoke("main")).Value;
        Assert.Equal(4, result.Count);
        for (int i = 0; i < result.Count; i++)
            Assert.Equal(0L, BitConverter.DoubleToInt64Bits(Assert.IsType<TsFloat64Value>(result.Get(i)).Value));
    }

    [Fact]
    public async Task DateMutators_KeepReferenceAcrossAwait()
    {
        var path = Fixture("async-selection");
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
        Assert.Equal("""[12,93,12,"RKARK"]""", await runtime.InvokeAsync<string>(Assert.Single(runtime.ActiveGeneration!.Modules.Keys), "main"));
    }

    [Fact]
    public async Task DateMutators_UseExistingJoinBudget()
    {
        var path = Fixture("join-budget");
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path)
            .ConfigureLimits(limits => limits.MaximumMemoryBytes = 1_000_000).BuildAsync();
        Assert.Equal("NaN", Show(runtime.Invoke("main")));

        await using var restricted = await new TypeSharpRuntimeBuilder().AddSourceFile(path)
            .ConfigureLimits(limits => limits.MaximumMemoryBytes = 7000).BuildAsync();
        Assert.Equal("4096", Show(restricted.Invoke("setup")));
        var error = Assert.Throws<InvalidOperationException>(() => restricted.Invoke("main"));
        Assert.Contains("joining Date argument", error.Message, StringComparison.Ordinal);

        await using var stepRestricted = await new TypeSharpRuntimeBuilder().AddSourceFile(path)
            .ConfigureLimits(limits => limits.MaximumInstructions = 500).BuildAsync();
        Assert.Equal("4096", Show(stepRestricted.Invoke("setup")));
        var quota = Assert.Throws<InvalidOperationException>(() => stepRestricted.Invoke("main"));
        Assert.Contains("Execution limit exceeded", quota.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DateMutators_ColdWarmAndReloadKeepReceiverAndLiveSlot()
    {
        const string original = """[[109,10,11,12,2000,12],13,13,13,12,"1970-01-01T00:00:02.000Z","\"1970-01-01T00:00:00.013Z\""]""";
        const string changed = """[[109,10,11,12,2000,12],13,14,14,12,"1970-01-01T00:00:02.000Z","\"1970-01-01T00:00:00.014Z\""]""";
        var folder = Directory.CreateTempSubdirectory("typesharp-date-mutators-");
        try
        {
            string path = Path.Combine(folder.FullName, "lifecycle.ts");
            string control = Path.Combine(folder.FullName, "link-control.ts");
            string source = await File.ReadAllTextAsync(Fixture("lifecycle"));
            await File.WriteAllTextAsync(path, source);
            File.Copy(Fixture("link-control"), control);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).AddSourceFile(control)
                .EnableHotReload().ConfigureHotReload(options => options.DebounceInterval = Timeout.InfiniteTimeSpan).BuildAsync();
            var live = runtime.ActiveGeneration!;
            Assert.Equal(original, Show(runtime.Invoke("mutationMain")));
            Assert.Equal(original, Show(runtime.Invoke("mutationMain")));
            Assert.Equal("[-1,59,999]", Show(runtime.Invoke("controlMain")));

            var frames = live.Modules.ToDictionary(pair => pair.Key, pair =>
                new TsModule(pair.Value.Name, pair.Value.FilePath, RoundTrip(pair.Value.Bytecode), live.Id + 1));
            var restored = new RuntimeGeneration(live.Id + 1, frames);
            for (int loop = 0; loop < 2; loop++)
            {
                Assert.Equal(original, Show(runtime.ExecuteWithGeneration(restored, "mutationMain", null)));
                Assert.Equal("[-1,59,999]", Show(runtime.ExecuteWithGeneration(restored, "controlMain", null)));
            }
            var linked = RoundTrip(runtime.GetInstalledLinkedModule(restored));
            var interpreter = new TypeSharp.VM.Interpreter.Interpreter();
            Assert.Equal(original, Show(interpreter.Execute(linked, "mutationMain")));

            await File.WriteAllTextAsync(path, source.Replace("site(box,13)", "site(box,14)", StringComparison.Ordinal));
            Assert.True(await runtime.ReloadAsync(path));
            Assert.Equal(changed, Show(runtime.Invoke("mutationMain")));
            Assert.Equal(original, Show(runtime.ExecuteWithGeneration(restored, "mutationMain", null)));
            Assert.Equal("[-1,59,999]", Show(runtime.Invoke("controlMain")));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DateMutators_LoadHistoricalProducersWithoutGuessingOrigin()
    {
        // Each old frame was emitted independently by published R17. Both
        // used the ambiguous legacy constructor spelling, regardless of the
        // original value binding; neither can acquire permission to mutate.
        const string mixed = """[["undefined","undefined","function","function"],"TypeErrorTypeError",1,8,8,1,[11,31],21,41,11,31,[102,103,31,31]]""";
        const string cold = """[["function","undefined","function","function"],"TypeError",2,8,8,1,[8,31],21,41,8,31,[102,103,31,31]]""";
        const string oldReads = """[11,"1970-01-01T00:00:00.011Z","\"1970-01-01T00:00:00.011Z\""]""";
        await using var runtime = await new TypeSharpRuntimeBuilder()
            .AddSourceFile(Fixture("old-builtin")).AddSourceFile(Fixture("old-lexical"))
            .AddSourceFile(Fixture("new-consumer")).BuildAsync();
        var live = runtime.ActiveGeneration!;
        Assert.Equal(cold, Show(runtime.Invoke("consumerMain")));

        var modules = live.Modules.ToDictionary(row => row.Key, row =>
        {
            var source = row.Value;
            var image = Path.GetFileNameWithoutExtension(source.FilePath) switch
            {
                "old-builtin" => LoadStock(source.FilePath, "4dc9b9464c53739dc9ef1609da38f082e8d307c1a2e7207335d390c17b2741d6"),
                "old-lexical" => LoadStock(source.FilePath, "12c0ee52be891458c4137af37e403054c4f307c71894c1b45aabcab3cefd5430"),
                _ => RoundTrip(source.Bytecode),
            };
            return new TsModule(source.Name, source.FilePath, image, live.Id + 1);
        });

        var restored = new RuntimeGeneration(live.Id + 1, modules);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(oldReads, Show(runtime.ExecuteWithGeneration(restored, "oldBuiltinMain", null)));
            Assert.Equal("[102,103,31,31]", Show(runtime.ExecuteWithGeneration(restored, "oldLexicalMain", null)));
            Assert.Equal(mixed, Show(runtime.ExecuteWithGeneration(restored, "consumerMain", null)));
        }
        var installed = RoundTrip(runtime.GetInstalledLinkedModule(restored));
        var interpreter = new TypeSharp.VM.Interpreter.Interpreter();
        Assert.Equal(mixed, Show(interpreter.Execute(installed, "consumerMain")));
    }

    private static BytecodeModule LoadStock(string sourcePath, string sha256)
    {
        byte[] original = File.ReadAllBytes(Path.ChangeExtension(sourcePath, ".stock.tsc"));
        Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant());
        using var read = new MemoryStream(original);
        var module = BytecodeSerializer.Deserialize(read);
        Assert.Equal(read.Length, read.Position);
        using var rewrite = new MemoryStream();
        BytecodeSerializer.Serialize(rewrite, module);
        Assert.Equal(original, rewrite.ToArray());
        return module;
    }

    private static BytecodeModule RoundTrip(BytecodeModule image)
    {
        using var cache = new MemoryStream();
        BytecodeSerializer.Serialize(cache, image);
        cache.Position = 0;
        var restored = BytecodeSerializer.Deserialize(cache);
        Assert.Equal(cache.Length, cache.Position);
        using var rewrite = new MemoryStream();
        BytecodeSerializer.Serialize(rewrite, restored);
        Assert.Equal(cache.ToArray(), rewrite.ToArray());
        return restored;
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Show(TsValue? value) => value switch
    {
        TsArrayValue arr => "[" + string.Join(",", Enumerable.Range(0, arr.Value.Count).Select(i => Show(arr.Value.Get(i)))) + "]",
        TsBoolValue b => b.Value ? "true" : "false",
        TsStringValue s => JsonSerializer.Serialize(s.Value, JsonOptions),
        TsVoid => "undefined",
        TsNull => "null",
        TsFloat64Value n => n.Value.ToString("R", CultureInfo.InvariantCulture),
        TsInt32Value n => n.Value.ToString(CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException("Unexpected Date witness result: " + value?.GetType().Name),
    };
}
