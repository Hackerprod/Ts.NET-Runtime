using TypeSharp.Hosting;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class JsonParseHostingOrdinaryTests
{
    [Fact]
    public async Task HostedParseUsesOrdinaryValuesAndVmLimits()
    {
        var directory = Directory.CreateTempSubdirectory("json-parse-ordinary-");
        try
        {
            string file = Path.Combine(directory.FullName, "input.ts");
            File.WriteAllText(file, """
                export function parseHost(s: string): any {
                    const parse = JSON.parse;
                    try { return JSON.stringify(parse(s)); }
                    catch (e) { const error: any = e; return error.name; }
                }
                """);
            TsValue[] input = [TsValue.FromString("""{"title":"Ada","items":[1,true,null]}""")];
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(file).BuildAsync();
            Assert.Equal("""{"title":"Ada","items":[1,true,null]}""",
                Assert.IsType<TsStringValue>(runtime.Invoke("parseHost", input)).Value);

            await using var constrained = await new TypeSharpRuntimeBuilder().AddSourceFile(file)
                .ConfigureLimits(limits => limits.MaximumMemoryBytes = 768).BuildAsync();
            Assert.Equal("RangeError", Assert.IsType<TsStringValue>(constrained.Invoke("parseHost", input)).Value);
        }
        finally { directory.Delete(recursive: true); }
    }
}
