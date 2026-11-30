using System.Globalization;
using System.Text.Json;
using System.Security.Cryptography;
using TypeSharp.Hosting;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class NativeDateStaticTests
{
    private static string Fixture(string name) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "NativeDateStatics", name + ".ts");

    [Theory]
    [InlineData("date-static-values", """["function","function","function",true,true,true,"undefined","undefined","undefined",0,0,0]""")]
    [InlineData("now-ignored-arguments", """["number","E",true]""")]
    [InlineData("parse-conversion", """[12,34,78,NaN,NaN,56,"stop","EdSOv"]""")]
    [InlineData("parse-native-date", """[1000,-1000,0,NaN]""")]
    [InlineData("utc-argument-evaluation", """[12,"ymxYM"]""")]
    [InlineData("utc-civil", """[951782400000,-2203891200000,975542458999,0,8640000000000000,NaN,-8640000000000000,NaN]""")]
    [InlineData("utc-conversion", """[12,NaN,"stop","TypeError","YMDdME"]""")]
    [InlineData("utc-defaults", """[NaN,NaN,0,0,NaN,NaN,-2208988800000,915148800000,-62198755200000,-59011459200000,-2208988800000]""")]
    [InlineData("static-own-no-cross", """["own",0,0]""")]
    [InlineData("static-utc", """[NaN,0,NaN,NaN,-2208988800000,915148800000,-62198755200000,-59011459200000,943920000000,978307200000,951782400000,-2203891200000,-3600000,60000,-8640000000000000,NaN,8640000000000000,NaN,992,Infinity]""")]
    [InlineData("static-order", """[0,0,0,true,true,"TypeError",-23225875200000,86400000,-1000,NaN,true,"EXYSVABM"]""")]
    public async Task DateStatics_MatchSupportedSource(string fixture, string expected)
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture(fixture)).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
        Assert.Equal(expected, Show(runtime.Invoke("main")));
    }

    [Fact]
    public async Task DateStatics_ParseCanonicalIsoWithoutLegacyFallback()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("iso-local")).BuildAsync();
        var output = Assert.IsType<TsArrayValue>(runtime.Invoke("main")).Value;
        string Slice(int start, int count) => string.Join(",", Enumerable.Range(start, count).Select(i => Show(output.Get(i))));
        Assert.Equal(34, output.Count);
        Assert.Equal("0,0,0,0,951955200000,1704153600000,NaN,NaN,NaN,NaN,NaN,NaN,NaN,NaN,NaN,0,0,NaN,0", Slice(0, 19));
        Assert.Equal("-62167219200000,253402300800000,-8639999999940001,8639999999940001,NaN,NaN,1710037800000", Slice(27, 7));
        // CTS tests run in an arbitrary host timezone; cross-zone DST
        // comparisons use this same fixture in fresh TZ-isolated processes.
        if (TimeZoneInfo.Local.HasSameRules(TimeZoneInfo.Utc))
            Assert.Equal("1704110400000,1719835200000,1710037800000,1730597400000,1712454300000,1728180900000,-62167219200000,253402300800000",
                Slice(19, 8));
        else
            Assert.Equal("NaN,NaN", Slice(25, 2));
    }

    [Fact]
    public async Task DateStatics_PreserveLexicalScopes()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder()
            .AddSourceFile(Fixture("lexical-main")).BuildAsync();
        await using var imported = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("lexical-other"))
            .AddSourceFile(Fixture("lexical-import")).BuildAsync();
        const string scopes = """[0,[11,22,33],80,"undefined",86400000,[41,42,43]]""";
        Assert.Equal(scopes, Show(runtime.Invoke("main")));
        Assert.Equal("[101,202,303,0]", Show(imported.Invoke("imported")));
        var vm = new TypeSharp.VM.Interpreter.Interpreter();
        var image = RoundTrip(runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!));
        var importedImage = RoundTrip(imported.GetInstalledLinkedModule(imported.ActiveGeneration!));
        for (int i = 0; i < 2; ++i)
        {
            Assert.Equal(scopes, Show(vm.Execute(image, "main")));
            Assert.Equal("[101,202,303,0]", Show(vm.Execute(importedImage, "imported")));
        }
    }

    [Theory]
    [InlineData("new Date(0).now()", "No member 'now'")]
    [InlineData("Date?.parse('1970')", "No member 'parse'")]
    [InlineData("Date.parse = (x: any) => 0", "readonly")]
    [InlineData("(new Date(0)).UTC(1970)", "No member 'UTC'")]
    public async Task DateStatics_AreNotInstanceOptionalReceiverOrWritableMembers(string expression, string diagnostic)
    {
        var temp = Directory.CreateTempSubdirectory("typesharp-date-fence-");
        try
        {
            var path = Path.Combine(temp.FullName, "fence.ts");
            await File.WriteAllTextAsync(path, $"export function main() {{ {expression}; }}");
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync());
            Assert.Contains(diagnostic, error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally { temp.Delete(recursive: true); }
    }

    [Fact]
    public async Task DateStatics_LinkRoundTripAndSampleSavedClock()
    {
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Fixture("clock-main"))
            .AddSourceFile(Fixture("clock-export")).BuildAsync();
        const string values = "[true,true,true,0,86400000]";
        Assert.Equal(values, Show(runtime.Invoke("values")));
        await CheckClock(() => runtime.Invoke("sample"));

        var live = runtime.ActiveGeneration!;
        var restored = new RuntimeGeneration(live.Id + 1, live.Modules.ToDictionary(row => row.Key, row =>
            new TsModule(row.Value.Name, row.Value.FilePath, RoundTrip(row.Value.Bytecode), live.Id + 1)));
        Assert.Equal(values, Show(runtime.ExecuteWithGeneration(restored, "values", null)));
        await CheckClock(() => runtime.ExecuteWithGeneration(restored, "sample", null));
        var image = RoundTrip(runtime.GetInstalledLinkedModule(restored));
        var vm = new TypeSharp.VM.Interpreter.Interpreter();
        Assert.Equal(values, Show(vm.Execute(image, "values")));
        await CheckClock(() => vm.Execute(image, "sample"));
    }

    [Fact]
    public void DateStatics_KeepStockHomonymousArtifactsOrdinary()
    {
        // Produced by the actual R18 public compiler from old-shadow.ts.
        var bytes = File.ReadAllBytes(Path.ChangeExtension(Fixture("old-shadow"), ".stock.tsc"));
        Assert.Equal("B5D05B99F3E9DE9074F71147B1C014A79C516B048DA3A9E4DA225D2441A12C24",
            Convert.ToHexString(SHA256.HashData(bytes)));
        using var stream = new MemoryStream(bytes);
        var image = BytecodeSerializer.Deserialize(stream);
        Assert.Equal(stream.Length, stream.Position);
        using var rewrite = new MemoryStream();
        BytecodeSerializer.Serialize(rewrite, image);
        Assert.Equal(bytes, rewrite.ToArray());
        var vm = new TypeSharp.VM.Interpreter.Interpreter();
        for (int i = 0; i < 2; ++i)
            Assert.Equal("[11,22,23,34]", Show(vm.Execute(image, "main")));
    }

    private static async Task CheckClock(Func<TsValue?> sample)
    {
        const int tolerance = 15;
        (long Lower, long Upper) Capture()
        {
            long before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var value = Assert.IsType<TsFloat64Value>(sample()).Value;
            long after = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Assert.True(after >= before, "Host clock moved backwards during a sample.");
            Assert.Equal(Math.Truncate(value), value);
            Assert.InRange(value, before - tolerance, after + tolerance);
            return (before - tolerance, after + tolerance);
        }
        var first = Capture();
        await Task.Delay(90);
        var second = Capture();
        Assert.True(second.Lower > first.Upper, "Independent clock brackets overlap.");
    }

    private static BytecodeModule RoundTrip(BytecodeModule image)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, image);
        stream.Position = 0;
        var restored = BytecodeSerializer.Deserialize(stream);
        Assert.Equal(stream.Length, stream.Position);
        using var rewrite = new MemoryStream();
        BytecodeSerializer.Serialize(rewrite, restored);
        Assert.Equal(stream.ToArray(), rewrite.ToArray());
        return restored;
    }

    private static string Show(TsValue? value) => value switch
    {
        TsArrayValue array => "[" + string.Join(",", Enumerable.Range(0, array.Value.Count).Select(i => Show(array.Value.Get(i)))) + "]",
        TsStringValue text => JsonSerializer.Serialize(text.Value),
        TsFloat64Value number => number.Value.ToString("R", CultureInfo.InvariantCulture),
        TsBoolValue b => b.Value ? "true" : "false",
        TsVoid => "undefined",
        _ => value?.ToString() ?? throw new InvalidOperationException("Missing witness result"),
    };
}
