using TypeSharp.Hosting;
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

    [Fact]
    public async Task OnlyDerivedClassesGetLineageRows()
    {
        await using var runtime = await BuildAsync(
            ("base.ts", "export class B { get x(): number { return 1; } } export class Plain {}"),
            ("child.ts", "import { B, Plain } from \"./base\"; export class C extends B {} export class P extends Plain {}"),
            ("other.ts", "class Q {} class R extends Q {} export function r(): void { new R(); }"),
            ("app.ts", "export function run(): string { return \"\"; }"));
        var modules = runtime.ActiveGeneration!.Modules;
        Assert.Equal("C:B,P:Plain", Rows(modules["child"].Bytecode));
        Assert.Equal("", Rows(modules["base"].Bytecode));
        Assert.Equal("R:Q", Rows(modules["other"].Bytecode));
        Assert.Equal(20, Version(modules["child"].Bytecode));
        Assert.NotEqual(20, Version(modules["base"].Bytecode));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReloadingABaseThatGainsAnAccessorReachesItsSubclasses(bool childAlsoChanged)
    {
        var dir = Directory.CreateTempSubdirectory("ts-rt87-");
        try
        {
            void Write(string name, string text) => File.WriteAllText(Path.Combine(dir.FullName, name + ".ts"), text);
            Write("base", "export class B {}");
            Write("child", "import { B } from \"./base\"; export class C extends B {}");
            Write("app", "import { C } from \"./child\"; export function run(): string { const c: any = new C(); return \"\" + c.x; }");
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            var errors = new List<string>();
            runtime.ReloadError += (_, e) => errors.Add(e.ModuleName);
            var before = runtime.ActiveGeneration!.Modules["child"];
            Assert.Equal("C:B", Rows(before.Bytecode));
            Assert.Equal("undefined", await runtime.InvokeAsync<string>("app", "run"));

            if (childAlsoChanged)
                Write("child", "import { B } from \"./base\"; export class C extends B { n: number = 1; }");
            Write("base", "export class B { get x(): number { return 7; } }");
            Assert.True(await runtime.ReloadAsync(Path.Combine(dir.FullName, "base.ts")));

            // The child's rows do not depend on what the base declares, so it needs no replacement.
            Assert.Same(before.Bytecode, runtime.ActiveGeneration!.Modules["child"].Bytecode);
            Assert.Equal("7", await runtime.InvokeAsync<string>("app", "run"));
            Assert.Empty(errors);
        }
        finally { dir.Delete(recursive: true); }
    }

    private static string Rows(BytecodeModule image) =>
        string.Join(",", (image.ClassLineage?.Rows ?? []).Select(r => r.Name + ":" + r.Base));

    private static int Version(BytecodeModule image)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, image);
        return BitConverter.ToInt32(stream.ToArray(), 4);
    }

    private static string[] Functions(BytecodeModule image) => image.Functions.Select(f => f.Name).ToArray();
}
