using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TypeSharp.Hosting;
using Xunit;

namespace TypeSharp.Tests;

// RT-47: the linker names a duplicated function `$module_<ToLinkSafeName(module)>_<name>`. The old mapping turned every
// non-alphanumeric character into `_`, so modules whose names differ only by punctuation (`a b` / `a_b` / `a-b` /
// `a.b` / `sub/x` / `sub_x`) produced the same prefix and failed with "duplicate function name" in the verifier.
public sealed class ModuleLinkNameTests
{
    private sealed class Project : IDisposable
    {
        public string Dir { get; } = Directory.CreateTempSubdirectory("ts-link-name-").FullName;
        private readonly List<string> _files = new();

        public Project Add(string relativePath, string source)
        {
            var path = Path.Combine(Dir, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, source);
            _files.Add(path);
            return this;
        }

        public TypeSharpRuntimeBuilder Builder(bool reversed)
        {
            var builder = new TypeSharpRuntimeBuilder();
            foreach (var file in reversed ? Enumerable.Reverse(_files) : _files)
                builder.AddSourceFile(file);
            return builder;
        }

        public void Dispose() => Directory.Delete(Dir, recursive: true);
    }

    public static IEnumerable<object[]> BothOrders() => new[] { new object[] { false }, new object[] { true } };

    private static async Task<string> RunAsync(Project project, bool reversed)
    {
        await using var runtime = await project.Builder(reversed).BuildAsync();
        return await runtime.InvokeAsync<string>("app", "run");
    }

    public static IEnumerable<object[]> CollidingPairs() => new[]
    {
        new object[] { "a b", "a_b" },
        new object[] { "a-b", "a_b" },
        new object[] { "a.b", "a_b" },
        new object[] { "sub/x", "sub_x" },
    };

    [Theory, MemberData(nameof(CollidingPairs))]
    public async Task ModulesWhoseNamesDifferOnlyByPunctuationLinkSeparately(string first, string second)
    {
        foreach (var reversed in new[] { false, true })
        {
            using var p = new Project()
                .Add(first + ".ts", "export function f(): number { return 1; }")
                .Add(second + ".ts", "export function f(): number { return 2; }")
                .Add("app.ts", $$"""
                    import { f as f1 } from "./{{first}}";
                    import { f as f2 } from "./{{second}}";
                    export function run(): string { return "" + (f1() * 10 + f2()); }
                    """);

            Assert.Equal("12", await RunAsync(p, reversed));
        }
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task ModulesWithoutFunctionsCollideNoMore(bool reversed)
    {
        // Even the module initialisers (`$module_init_...`) used to collide.
        using var p = new Project()
            .Add("a b.ts", "export const x = 1;")
            .Add("a_b.ts", "export const x = 2;")
            .Add("app.ts", """
                import { x as x1 } from "./a b";
                import { x as x2 } from "./a_b";
                export function run(): string { return "" + (x1 * 10 + x2); }
                """);

        Assert.Equal("12", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task CrossImportBetweenCollidingModules(bool reversed)
    {
        using var p = new Project()
            .Add("sub/x.ts", """
                import { g } from "../sub_x";
                export function f(): number { return g() + 1; }
                """)
            .Add("sub_x.ts", """
                export function g(): number { return 70; }
                export function f(): number { return 3; }
                """)
            .Add("app.ts", """
                import { f as f1 } from "./sub/x";
                import { f as f2 } from "./sub_x";
                export function run(): string { return "" + (f1() + f2()); }
                """);

        Assert.Equal("74", await RunAsync(p, reversed));
    }

    // Module state and initialisation order with three colliding modules.
    [Theory, MemberData(nameof(BothOrders))]
    public async Task ThreeCollidingModulesKeepTheirOwnStateAndInitOrder(bool reversed)
    {
        using var p = new Project()
            .Add("a b.ts", """
                export const base = 5 + 5;
                let cnt = base;
                export function bump(): number { cnt += 1; return cnt; }
                """)
            .Add("a_b.ts", """
                import { base } from "./a b";
                let cnt = base * 2;
                export function bump(): number { cnt += 1; return cnt; }
                export function peek(): number { return cnt; }
                """)
            .Add("a-b.ts", """
                import { peek } from "./a_b";
                let cnt = peek() + 10;
                export function bump(): number { cnt += 1; return cnt; }
                """)
            .Add("app.ts", """
                import { bump as b1 } from "./a b";
                import { bump as b2 } from "./a_b";
                import { bump as b3 } from "./a-b";
                export function run(): string {
                    const r: number[] = [b1(), b1(), b2(), b3(), b1(), b3()];
                    return r.join(",");
                }
                """);

        Assert.Equal("11,12,21,31,13,32", await RunAsync(p, reversed));
    }

    // Uint8Array length origins and tagged-template references carry the link prefix: a real link must verify them.
    [Theory, MemberData(nameof(BothOrders))]
    public async Task Uint8ArrayLengthAndTaggedTemplatesLinkInCollidingModules(bool reversed)
    {
        using var p = new Project()
            .Add("a b.ts", """
                const u = new Uint8Array(3);
                function tag(p: any): any { return p; }
                export function f(): number { return u.length + tag`x${1}y`.length; }
                """)
            .Add("a_b.ts", """
                const u = new Uint8Array(4);
                function tag(p: any): any { return p; }
                export function f(): number { return u.length + tag`x${1}y`.length; }
                """)
            .Add("app.ts", """
                import { f as f1 } from "./a b";
                import { f as f2 } from "./a_b";
                export function run(): string { return "" + (f1() * 10 + f2()); }
                """);

        Assert.Equal("56", await RunAsync(p, reversed));
    }

    // The prefix escaping cannot fix the `$module_<prefix>_<name>` join itself: module `a` + `b_c` and module `a_b` + `c`
    // spell the same linked name. The linker says so instead of failing in the verifier.
    [Theory, MemberData(nameof(BothOrders))]
    public async Task PrefixJoinCollisionReportsBothModules(bool reversed)
    {
        using var p = new Project()
            .Add("a.ts", "export function b_c(): number { return 1; }")
            .Add("a_b.ts", "export function c(): number { return 2; }")
            .Add("x.ts", "export function b_c(): number { return 3; } export function c(): number { return 4; }")
            .Add("app.ts", """
                import { b_c } from "./a";
                import { c } from "./a_b";
                export function run(): string { return "" + (b_c() + c()); }
                """);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(p, reversed));
        Assert.Contains("Linked function name '$module_a_b_c' is produced by ", failure.Message);
        Assert.Contains("'b_c' in module 'a'", failure.Message);
        Assert.Contains("'c' in module 'a_b'", failure.Message);
        Assert.EndsWith("; rename one of the functions or modules.", failure.Message);
    }

    [Fact]
    public async Task DottedNonDeclarationFileImports()
    {
        using var p = new Project()
            .Add("c.util.ts", "export function f(): number { return 7; }")
            .Add("app.ts", """
                import { f } from "./c.util";
                export function run(): string { return "" + f(); }
                """);

        Assert.Equal("7", await RunAsync(p, false));
    }

    // Documents current behaviour: declaration files are never executable modules.
    [Fact]
    public async Task DeclarationFileIsNotAnImportableModule()
    {
        using var p = new Project()
            .Add("c.d.ts", "export function f(): number { return 7; }")
            .Add("app.ts", """
                import { f } from "./c.d";
                export function run(): string { return "" + f(); }
                """);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => p.Builder(false).BuildAsync());
        Assert.Contains("Module 'c.d' not found", failure.Message);
    }

    [Theory]
    [InlineData("left", "left")]
    [InlineData("right", "right")]
    [InlineData("a_b", "a_b")]
    [InlineData("Auth", "Auth")]
    [InlineData("modules_Auth", "modules_Auth")]
    [InlineData("my_xml", "my_xml")]
    [InlineData("a b", "a_X20_b")]
    [InlineData("a-b", "a_X2D_b")]
    [InlineData("a.b", "a_X2E_b")]
    [InlineData("sub/x", "sub_X2F_x")]
    [InlineData("a_Xb", "a_X5F_Xb")]
    [InlineData("_X", "_X5F_X")]
    [InlineData("", "_X_")]
    [InlineData(" ", "_X20_")]
    public void ToLinkSafeNameKeepsPlainNamesAndEscapesTheRest(string name, string expected) =>
        Assert.Equal(expected, TypeSharpRuntime.ToLinkSafeName(name));

    [Fact]
    public void ToLinkSafeNameIsInjective()
    {
        // Contains `_`, `X`, hex digits, a precomposed and a combining character, and both halves of a surrogate pair.
        string[] alphabet = { "a", "_", "X", "-", "/", ".", " ", "\u00E9", "5", "F", "\u0301", "\uD83D", "\uDE00" };
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        var current = new List<string> { "" };
        for (int length = 0; length <= 4; length++)
        {
            foreach (var input in current)
            {
                var output = TypeSharpRuntime.ToLinkSafeName(input);
                if (seen.TryGetValue(output, out var other))
                    Assert.Fail($"'{other}' and '{input}' both map to '{output}'");
                seen[output] = input;
            }
            if (length == 4) break;
            current = current.SelectMany(prefix => alphabet.Select(a => prefix + a)).ToList();
        }

        Assert.True(seen.Count > 30000);
    }

    [Fact]
    public void LinkPrefixSatisfiesTheVerifierAlphabet()
    {
        foreach (var name in new[] { "a b", "sub/x", "a-b", "a.b", "\u00E9", "e\u0301", "\uD83D\uDE00", "_X", "", "x_X_y", "C:\\tmp\\m" })
            Assert.All(TypeSharpRuntime.ToLinkSafeName(name), c => Assert.True(char.IsLetterOrDigit(c) || c == '_', $"'{c}' in '{name}'"));
    }
}
