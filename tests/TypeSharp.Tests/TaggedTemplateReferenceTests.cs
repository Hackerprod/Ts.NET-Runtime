using System.Buffers.Binary;
using System.Text.Json;
using TypeSharp.Hosting;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class TaggedTemplateReferenceTests
{
    private static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "TaggedTemplates", $"r12-{name}.ts");
    private const string GetterRun = """[["holder","known",5,"RKGST"],"RKGST"]""";
    private const string GlobalRun = """[["mutated","first",7,"RGSM"],"TypeError",["own","third",2,"RGSMRKARAO"],"TypeError",["mutated","fifth",2,"RGSMRKARAORKARKGAO"],"RGSMRKARAORKARKGAO"]""";

    [Theory]
    [InlineData("abrupt", """["getter","key","TypeError","sub","RKGRXNOBS"]""")]
    [InlineData("global", GlobalRun)]
    [InlineData("getter-own", GetterRun)]
    [InlineData("identity", """[["site","x\n","x\\n",3],["site",true,true,3],[false,false],[true,"d"],[true,"z"]]""")]
    [InlineData("native-collision", """[["managed","a","M"],["managed","b","MGM"]]""")]
    [InlineData("reference", """[["one","a","\\n",6,"KF"],["two","b","\\t",8,"KFKD"],[true,"mutated","c",9,"KFKDSO"]]""")]
    [InlineData("direct-control", """[undefined,"u",5]""")]
    [InlineData("erased-map-capture", """[["property",8,"RKSP"],["storage",9,"RKSPTAE"],"RKSPTAE"]""")]
    [InlineData("erased-map-barriers", """["TypeError","stop","TypeError",["plain",5,"KSKANOKSP"],["string",5,"KSKANOKSPSE"],["number",5,"KSKANOKSPSESE"],"KSKANOKSPSESE"]""")]
    [InlineData("erased-map-direct", """["read","call","KPKP"]""")]
    public async Task PhysicalSourceAndRetainedRuntime(string name, string expected)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture(name)).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
        Assert.Equal(expected, Show(runtime.Invoke("main")));
    }

    [Fact]
    public async Task OwnPresenceIsDistinctFromMissingAndOtherImageCannotMintGetter()
    {
        string path = Fixture("getter-own");
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
        Assert.Equal(GetterRun, Show(runtime.Invoke("main")));
        var receiver = Assert.IsType<TsObjectValue>(runtime.Invoke("expose"));
        foreach (var present in new[] { TsValue.Null, TsValue.Void, TsValue.FromInt32(19) })
        {
            receiver.Value.SetField("tag", present);
            Assert.Equal("""["TypeError","RKS"]""", Show(runtime.Invoke("main")));
        }
        var own = Assert.IsType<TsFunctionValue>(runtime.Invoke("exposeOwn"));
        receiver.Value.SetField("tag", own);
        Assert.Equal("""[["holder","known",5,"RKST"],"RKST"]""", Show(runtime.Invoke("main")));
        Assert.True(receiver.Value.Fields.Remove("tag"));
        Assert.Equal(GetterRun, Show(runtime.Invoke("main")));

        await using var independent = await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
        var foreign = Assert.IsType<TsObjectValue>(independent.Invoke("expose"));
        Assert.NotSame(receiver.Value, foreign.Value);
        runtime.Invoke("install", [foreign]);
        Assert.Equal("""["TypeError","RKS"]""", Show(runtime.Invoke("main")));
        foreign.Value.SetField("tag", own);
        Assert.Equal("""[["holder","known",5,"RKST"],"RKST"]""", Show(runtime.Invoke("main")));
    }

    [Fact]
    public async Task NewFeatureRoundTripsAndRelinksWithAnOldImage()
    {
        string companion = Path.Combine(Path.GetDirectoryName(Fixture("global"))!, "linked-companion.ts");
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("global"))
            .AddSourceFile(companion).BuildAsync();
        Assert.Equal(GlobalRun, Show(runtime.Invoke("main")));
        Assert.Equal(GlobalRun, Show(runtime.Invoke("main")));

        var generation = runtime.ActiveGeneration!;
        var warmed = generation.Modules.ToDictionary(kv => kv.Key, kv =>
        {
            var module = kv.Value;
            using var bytes = new MemoryStream();
            BytecodeSerializer.Serialize(bytes, module.Bytecode);
            int version = BinaryPrimitives.ReadInt32LittleEndian(bytes.ToArray().AsSpan(4));
            Assert.Equal(module.FilePath.EndsWith("r12-global.ts", StringComparison.Ordinal) ? 12 : 11, version);
            bytes.Position = 0;
            var reconstructed = BytecodeSerializer.Deserialize(bytes);
            using var repeat = new MemoryStream();
            BytecodeSerializer.Serialize(repeat, reconstructed);
            Assert.Equal(bytes.ToArray(), repeat.ToArray());
            return new TsModule(module.Name, module.FilePath, reconstructed, generation.Id + 1);
        });
        var warm = new RuntimeGeneration(generation.Id + 1, warmed);
        Assert.Equal(GlobalRun, Show(runtime.ExecuteWithGeneration(warm, "main", null)));
        Assert.Equal(GlobalRun, Show(runtime.ExecuteWithGeneration(warm, "main", null)));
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
