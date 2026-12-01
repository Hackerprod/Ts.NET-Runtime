using System.Text.RegularExpressions;
using TypeSharp.Hosting;
using TypeSharp.Hosting.StdLib;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-07 through the hosting pipeline: TypeSharpRuntimeBuilder -> compile -> verify -> run.
public sealed class UriGlobalsHostingTests
{
    [Fact]
    public async Task EncodeDecodeRoundTripThroughRuntimeBuilder()
    {
        const string source = """
            export function main(input: string): string {
                const encoded = encodeURIComponent(input);
                return encoded + "|" + decodeURIComponent(encoded) + "|" + encodeURI("a b/c?d=é") + "|" + decodeURI("%41%2f%3F");
            }
            """;
        Assert.Equal("a%20b%26%C3%A9%F0%9F%98%80|a b&é😀|a%20b/c?d=%C3%A9|A%2f%3F",
            Text(await Execute(source, TsValue.FromString("a b&é😀"))));
    }

    [Fact]
    public async Task HostPassedLoneSurrogateAndMalformedInputThrowUriError()
    {
        const string source = """
            export function main(input: string): string {
                try { return encodeURIComponent(input); }
                catch (e: any) { return e.name + ":" + e.message; }
            }
            export function dec(input: string): string {
                try { return decodeURIComponent(input); }
                catch (e: any) { return e.name + ":" + e.message; }
            }
            """;
        Assert.Equal("URIError:URI malformed", Text(await Execute(source, TsValue.FromString("\uD800"))));
        Assert.Equal("URIError:URI malformed", Text(await Execute(source, "dec", TsValue.FromString("%E0%80%80"))));
        Assert.Equal("ok", Text(await Execute(source, "dec", TsValue.FromString("%6F%6b"))));
    }

    [Fact]
    public async Task UserFunctionsNamedLikeBuiltinsWin()
    {
        Assert.Equal("mine:a b", Text(await Execute("""
            function encodeURIComponent(value: string): string { return "mine:" + value; }
            export function main(input: string): string { return encodeURIComponent(input); }
            """, TsValue.FromString("a b"))));
        Assert.Equal("lenient", Text(await Execute("""
            function decodeURIComponent(value: string): string { return "lenient"; }
            export function main(input: string): string { return decodeURIComponent(input); }
            """, TsValue.FromString("%"))));
    }

    [Fact]
    public async Task UserClassNamedUrlSearchParamsWins()
    {
        Assert.Equal("local:k", Text(await Execute("""
            class URLSearchParams {
                get(name: string): string { return "local:" + name; }
            }
            export function main(input: string): string { return new URLSearchParams().get(input); }
            """, TsValue.FromString("k"))));
    }

    [Fact]
    public async Task UrlSearchParamsRoundTripThroughRuntimeBuilder()
    {
        const string source = """
            export function main(input: string): string {
                const p = new URLSearchParams(input);
                p.append("z", "é &");
                p.sort();
                const copy = new URLSearchParams(p);
                p.delete("a");
                let seen = "";
                for (const e of copy) { seen += e[0] + "=" + e[1] + ";"; }
                return p.toString() + "|" + copy.toString() + "|" + seen + "|" + copy.size + "|" + JSON.stringify(copy);
            }
            """;
        Assert.Equal("b=2&z=%C3%A9+%26|a=1&b=2&z=%C3%A9+%26|a=1;b=2;z=é &;|3|{}",
            Text(await Execute(source, TsValue.FromString("?b=2&a=1"))));
    }

    // ---- multi-module: shadowing is decided per call site, never by a global name probe ----

    [Theory]
    [InlineData("util", "other")]
    [InlineData("a_util", "z_other")]
    [InlineData("z_util", "a_other")]
    public async Task PrivateShadowInOneModuleDoesNotAffectOthers(string util, string other)
    {
        var files = new Dictionary<string, string>
        {
            [util] = "export function enc(s: string): string { return encodeURIComponent(s) + '|' + new URLSearchParams('a=1&b=2').toString(); }",
            [other] = "function encodeURIComponent(s: string): string { return 'shadow'; }\n" +
                      "class URLSearchParams { toString(): string { return 'local'; } }\n" +
                      "export function own(s: string): string { return encodeURIComponent(s) + '|' + new URLSearchParams().toString(); }",
            ["app"] = $"import {{ enc }} from './{util}';\nimport {{ own }} from './{other}';\n" +
                      "export function main(): string { return enc('a b') + '#' + own('a b'); }",
        };
        Assert.Equal("a%20b|a=1&b=2#shadow|local", await RunModules(files));
    }

    [Theory]
    [InlineData("util", "other")]
    [InlineData("z_util", "a_other")]
    public async Task ImportedShadowWinsInImporterOnly(string util, string other)
    {
        var files = new Dictionary<string, string>
        {
            [util] = "export function enc(s: string): string { return encodeURIComponent(s); }",
            [other] = "export function encodeURIComponent(s: string): string { return 'imported:' + s; }",
            ["app"] = $"import {{ enc }} from './{util}';\nimport {{ encodeURIComponent }} from './{other}';\n" +
                      "export function main(): string { return encodeURIComponent('a b') + '#' + enc('a b'); }",
        };
        Assert.Equal("imported:a b#a%20b", await RunModules(files));
    }

    [Fact]
    public async Task TwoModulesWithPrivateShadowsKeepTheirOwn()
    {
        var files = new Dictionary<string, string>
        {
            ["one"] = "function encodeURIComponent(s: string): string { return 'one'; }\nexport function f(): string { return encodeURIComponent('x'); }",
            ["two"] = "function encodeURIComponent(s: string): string { return 'two'; }\nexport function g(): string { return encodeURIComponent('x'); }",
            ["three"] = "export function h(): string { return encodeURIComponent('x y'); }",
            ["app"] = "import { f } from './one';\nimport { g } from './two';\nimport { h } from './three';\n" +
                      "export function main(): string { return f() + g() + h(); }",
        };
        Assert.Equal("onetwox%20y", await RunModules(files));
    }

    private static async Task<string> RunModules(Dictionary<string, string> files)
    {
        var directory = Directory.CreateTempSubdirectory("uri-globals-modules-");
        try
        {
            foreach (var (name, source) in files)
                File.WriteAllText(Path.Combine(directory.FullName, name + ".ts"), source);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName).BuildAsync();
            return await runtime.InvokeAsync<string>("app", "main");
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void ManifestEntriesAreRegisteredWithExistingTests()
    {
        foreach (var name in new[] { "UriFunctions", "URLSearchParams" })
        {
            var capability = StandardLibraryManifest.Find(name);
            Assert.NotNull(capability);
            Assert.Equal(StandardCapabilityStatus.Supported, capability.Status);
            Assert.NotEmpty(capability.Tests);
        }
    }

    // Guard: every RT-07 global declared in the template typings must exist in the binder,
    // and every declared URLSearchParams member must bind and run.
    [Fact]
    public async Task TemplateTypingsMatchBinderGlobals()
    {
        string declarations = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "templates", "standard-ts", "types", "typesharp-runtime.d.ts"));
        int start = declarations.IndexOf("// URI component functions", StringComparison.Ordinal);
        Assert.True(start >= 0);
        string section = declarations[start..];

        var functions = Regex.Matches(section, @"(?m)^declare function (\w+)\(").Select(m => m.Groups[1].Value).ToArray();
        var constants = Regex.Matches(section, @"(?m)^declare const (\w+):").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(["decodeURI", "decodeURIComponent", "encodeURI", "encodeURIComponent"], functions.Order().ToArray());
        Assert.Equal(["URIError", "URLSearchParams"], constants.Order().ToArray());

        var usp = Assert.Single(Regex.Matches(section, @"(?ms)^interface URLSearchParams\s*\{(.*?)^\}"));
        var members = Regex.Matches(usp.Groups[1].Value, @"(?m)^\s*(?:readonly )?(\w+)[(:]").Select(m => m.Groups[1].Value).ToArray();
        Assert.Contains("append", members);
        Assert.Contains("size", members);
        Assert.Equal(13, members.Length);

        var calls = string.Join(" ", functions.Select(f => $"r += {f}('a');"));
        var memberCalls = string.Join(" ", members.Where(m => m != "size" && m != "forEach")
            .Select(m => m switch
            {
                "append" or "set" => $"p.{m}('k','v');",
                "delete" or "get" or "getAll" or "has" => $"p.{m}('k');",
                _ => $"p.{m}();",
            }));
        string source = $$"""
            export function main(): string {
                let r = "";
                {{calls}}
                const e: any = new URIError("x");
                const p = new URLSearchParams();
                {{memberCalls}}
                p.forEach((v: string, k: string) => { r += k; });
                return r + e.message + p.size;
            }
            """;
        Assert.StartsWith("a", Text(await Execute(source)));
    }

    private static string Text(TsValue? value) => Assert.IsType<TsStringValue>(value).Value;

    private static Task<TsValue?> Execute(string source, TsValue arg) => Execute(source, "main", arg);

    private static Task<TsValue?> Execute(string source) => Execute(source, "main");

    private static async Task<TsValue?> Execute(string source, string function, params TsValue[] args)
    {
        var directory = Directory.CreateTempSubdirectory("uri-globals-");
        try
        {
            string file = Path.Combine(directory.FullName, "input.ts");
            File.WriteAllText(file, source);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(file).BuildAsync();
            return runtime.Invoke(function, args);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "TypeSharp.sln"))) return dir.FullName;
        throw new DirectoryNotFoundException("Could not locate TypeSharp.sln.");
    }
}
