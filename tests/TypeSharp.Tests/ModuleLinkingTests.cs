using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TypeSharp.Hosting;
using Xunit;

namespace TypeSharp.Tests;

// RT-05: function values and calls across modules. Importers must reach the
// exporter's function even when several modules declare the same name (the
// linker renames those), through aliases, barrels, default and namespace imports.
public sealed class ModuleLinkingTests
{
    private sealed class Project : IDisposable
    {
        public string Dir { get; } = Directory.CreateTempSubdirectory("ts-module-link-").FullName;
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

    private static async Task<string> BuildErrorAsync(Project project)
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => project.Builder(false).BuildAsync());
        return failure.Message;
    }

    private const string Routes1 = "export function handleAuthorize(r: number): number { return r + 1; }";
    private const string Routes2 = "export function handleAuthorize(r: number): number { return r + 100; }";

    [Theory, MemberData(nameof(BothOrders))]
    public async Task DuplicateExportedNamesResolveThroughAliases(bool reversed)
    {
        using var p = new Project()
            .Add("aroutes.ts", Routes1)
            .Add("broutes.ts", Routes2)
            .Add("app.ts", """
                import { handleAuthorize as a } from "./aroutes";
                import { handleAuthorize as b } from "./broutes";
                export function run(): string { return "" + a(1) + "," + b(1) + "," + [1].map(a)[0] + "," + [1].map(b)[0]; }
                """);

        Assert.Equal("2,101,2,101", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task DuplicateExportedNameImportedWithoutAliasFromThirdModule(bool reversed)
    {
        using var p = new Project()
            .Add("aroutes.ts", Routes1)
            .Add("broutes.ts", Routes2)
            .Add("zthird.ts", """
                import { handleAuthorize } from "./broutes";
                export function viaB(): number { return handleAuthorize(1); }
                export const fn = handleAuthorize;
                """)
            .Add("app.ts", """
                import { handleAuthorize } from "./aroutes";
                import { viaB, fn } from "./zthird";
                export function run(): string { return "" + handleAuthorize(1) + "," + viaB() + "," + fn(1); }
                """);

        Assert.Equal("2,101,101", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task ImportedNameMayMatchALocalFunctionOfTheImporter(bool reversed)
    {
        using var p = new Project()
            .Add("aroutes.ts", Routes1)
            .Add("app.ts", """
                import { handleAuthorize as remote } from "./aroutes";
                function handleAuthorize(r: number): number { return r + 1000; }
                export function run(): string { return "" + remote(1) + "," + handleAuthorize(1); }
                """);

        Assert.Equal("2,1001", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task PrivateFunctionWithTheSameNameAsAnExportDoesNotShadowIt(bool reversed)
    {
        using var p = new Project()
            .Add("aroutes.ts", Routes1)
            .Add("bprivate.ts", """
                function handleAuthorize(r: number): number { return r + 100; }
                export function viaPrivate(r: number): number { return handleAuthorize(r); }
                """)
            .Add("app.ts", """
                import { handleAuthorize } from "./aroutes";
                import { viaPrivate } from "./bprivate";
                export function run(): string { return "" + handleAuthorize(1) + "," + viaPrivate(1) + "," + [1].map(handleAuthorize)[0]; }
                """);

        Assert.Equal("2,101,2", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task DuplicateNamesReExportedThroughABarrel(bool reversed)
    {
        using var p = new Project()
            .Add("aroutes.ts", Routes1)
            .Add("broutes.ts", Routes2)
            .Add("mbarrel.ts", """
                export { handleAuthorize } from "./aroutes";
                export { handleAuthorize as other } from "./broutes";
                """)
            .Add("app.ts", """
                import { handleAuthorize, other } from "./mbarrel";
                export function run(): string { return "" + handleAuthorize(1) + "," + other(1) + "," + [2].map(other)[0]; }
                """);

        Assert.Equal("2,101,102", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task HandlerValuesAreReferencesNotCallResultsForHostCallbacks(bool reversed)
    {
        var received = new List<string>();
        using var p = new Project()
            .Add("aroutes.ts", Routes1)
            .Add("broutes.ts", Routes2)
            .Add("app.ts", """
                import { handleAuthorize as a } from "./aroutes";
                import { handleAuthorize as b } from "./broutes";
                export function run(): string { on("a", a); on("b", b); return typeof a + "," + typeof b; }
                """);

        await using var runtime = await p.Builder(reversed)
            .RegisterHostFunction("h", "on", args =>
            {
                received.Add(args[0] + "=" + args[1].GetType().Name);
                return null;
            })
            .BuildAsync();

        Assert.Equal("function,function", await runtime.InvokeAsync<string>("app", "run"));
        Assert.Equal(2, received.Count);
        Assert.All(received, entry => Assert.EndsWith("=TsFunctionValue", entry, StringComparison.Ordinal));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task ExportDefaultIdentifier(bool reversed)
    {
        using var p = new Project()
            .Add("zroutes.ts", """
                function handleAuthorize(r: number): number { return r + 1; }
                export default handleAuthorize;
                """)
            .Add("app.ts", """
                import hd from "./zroutes";
                export function run(): string { return "" + hd(1) + "," + [1].map(hd)[0]; }
                """);

        Assert.Equal("2,2", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task ExportDefaultIdentifierOfNonLiteralConstAndSameNamedDefaults(bool reversed)
    {
        using var p = new Project()
            .Add("zvalue.ts", """
                function mk(): number { return 7; }
                const answer = mk();
                export default answer
                """)
            .Add("aroutes.ts", """
                function handle(r: number): number { return r + 1; }
                export default handle;
                """)
            .Add("broutes.ts", """
                function handle(r: number): number { return r + 100; }
                export default handle;
                """)
            .Add("app.ts", """
                import value from "./zvalue";
                import a from "./aroutes";
                import b from "./broutes";
                export function run(): string { return "" + value + "," + a(1) + "," + b(1); }
                """);

        Assert.Equal("7,2,101", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task NamespaceImportCallsAndValues(bool reversed)
    {
        using var p = new Project()
            .Add("zroutes.ts", """
                function mk(): number { return 9; }
                export const base = mk();
                export function handle(r: number): number { return r + base; }
                """)
            .Add("app.ts", """
                import * as m from "./zroutes";
                export function run(): string { return "" + m.handle(5) + "," + [1, 2].map(m.handle).join("-") + "," + m.base; }
                """);

        Assert.Equal("14,10-11,9", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task NamespaceImportsOfModulesWithTheSameFunctionName(bool reversed)
    {
        using var p = new Project()
            .Add("aroutes.ts", Routes1)
            .Add("broutes.ts", Routes2)
            .Add("app.ts", """
                import * as a from "./aroutes";
                import * as b from "./broutes";
                const pick = a.handleAuthorize;
                export function run(): string { return "" + a.handleAuthorize(1) + "," + b.handleAuthorize(1) + "," + pick(2) + "," + [1].map(b.handleAuthorize)[0]; }
                """);

        Assert.Equal("2,101,3,101", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task NamespaceImportWithClassValues(bool reversed)
    {
        using var p = new Project()
            .Add("zshapes.ts", """
                export class Box {
                    size: number;
                    constructor(size: number) { this.size = size; }
                    double(): number { return this.size * 2; }
                }
                export function makeBox(size: number): Box { return new Box(size); }
                """)
            .Add("app.ts", """
                import * as s from "./zshapes";
                export function run(): string {
                    const box = s.makeBox(4);
                    return "" + box.double();
                }
                """);

        Assert.Equal("8", await RunAsync(p, reversed));
    }

    [Fact]
    public async Task NamespaceImportOfUnknownMemberIsACompileError()
    {
        using var p = new Project()
            .Add("aroutes.ts", Routes1)
            .Add("app.ts", """
                import * as m from "./aroutes";
                export function run(): string { return "" + m.missing(1); }
                """);

        Assert.Contains("'missing' is not exported", await BuildErrorAsync(p));
    }

    [Fact]
    public async Task NamespaceObjectAsAStandaloneValueIsACompileError()
    {
        using var p = new Project()
            .Add("aroutes.ts", Routes1)
            .Add("app.ts", """
                import * as m from "./aroutes";
                export function run(): string { const all = m; return "" + all; }
                """);

        Assert.Contains("Namespace import 'm'", await BuildErrorAsync(p));
    }
}
