using TypeSharp.VM.Bytecode;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-87: how accessors are spelled in an image.
public sealed class ClassAccessorImageTests
{
    [Fact]
    public async Task StaticAccessorsHaveTheirOwnSpellingAndKeepWorkingByClassName()
    {
        const string source = """
            class S {
                static n: number = 1;
                static get x(): number { return S.n; }
                static set x(v: number) { S.n = v; }
                get y(): number { return 7; }
            }
            class T extends S {}
            export function run(): string { S.x = 5; S.x += 2; return "" + S.x + "," + T.x + "," + new S().y; }
            """;
        await using var runtime = await BuildAsync(("app.ts", source));
        Assert.Equal("7,7,7", await runtime.InvokeAsync<string>("app", "run"));
        var names = Functions(runtime.ActiveGeneration!.Modules["app"].Bytecode);
        Assert.Contains("S::sget:x", names);
        Assert.Contains("S::sset:x", names);
        Assert.Contains("S::get:y", names);
        Assert.DoesNotContain("S::get:x", names);
    }

    private static string[] Functions(BytecodeModule image) => image.Functions.Select(f => f.Name).ToArray();
}
