using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TypeSharp.Hosting;
using Xunit;

namespace TypeSharp.Tests;

// RT-30 (mitigation): two modules declaring a same-named class with runtime
// members used to link silently and dispatch to null / the wrong module. They
// are now rejected with a diagnostic naming the class and both files. Per-module
// class identity (RT-30b) is still open.
public sealed class DuplicateClassDiagnosticTests
{
    private sealed class Project : IDisposable
    {
        public string Dir { get; } = Directory.CreateTempSubdirectory("ts-dup-class-").FullName;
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

    private static async Task<string> RejectedAsync(Project project, bool reversed, string className, string first, string second)
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => project.Builder(reversed).BuildAsync());
        Assert.Contains($"'{className}'", failure.Message);
        Assert.Contains(first, failure.Message);
        Assert.Contains(second, failure.Message);
        Assert.True(!failure.Message.Contains("$module_"), failure.Message);
        Assert.True(!failure.Message.Contains((char)1), failure.Message);
        return failure.Message;
    }

    private static async Task<string> RunAsync(Project project, bool reversed)
    {
        await using var runtime = await project.Builder(reversed).BuildAsync();
        return await runtime.InvokeAsync<string>("app", "run");
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task ExportedClassesWithMethodsInTwoModulesAreRejectedEvenWhenUsedInThirdFile(bool reversed)
    {
        using var p = new Project()
            .Add("a.ts", "export class Box { v = 1; get(): number { return this.v; } }")
            .Add("b.ts", "export class Box { v = 2; get(): number { return this.v; } }")
            .Add("app.ts", """
                import { Box as A } from "./a";
                import { Box as B } from "./b";
                export function run(): string { return "" + new A().get() + new B().get(); }
                """);
        await RejectedAsync(p, reversed, "Box", "a.ts", "b.ts");
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task DuplicateIsRejectedEvenWhenNothingImportsIt(bool reversed)
    {
        using var p = new Project()
            .Add("one.ts", "export function one(): number { return new Box().get(); } class Box { get(): number { return 1; } }")
            .Add("two.ts", "export function two(): number { return new Box().get(); } class Box { get(): number { return 2; } }");
        await RejectedAsync(p, reversed, "Box", "one.ts", "two.ts");
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task NonExportedPrivateClassesAreRejected(bool reversed)
    {
        using var p = new Project()
            .Add("a.ts", "class P { n = 1; } export function fa(): number { return new P().n; }")
            .Add("b.ts", "class P { n = 2; } export function fb(): number { return new P().n; }");
        await RejectedAsync(p, reversed, "P", "a.ts", "b.ts");
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task FieldOnlyClassesAreRejected(bool reversed)
    {
        using var p = new Project()
            .Add("a.ts", "export class Pt { x = 1; }")
            .Add("b.ts", "export class Pt { x = 2; }");
        await RejectedAsync(p, reversed, "Pt", "a.ts", "b.ts");
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task StaticOnlyClassesAreRejected(bool reversed)
    {
        using var p = new Project()
            .Add("a.ts", "export class S { static n = 1; }")
            .Add("b.ts", "export class S { static n = 100; }");
        await RejectedAsync(p, reversed, "S", "a.ts", "b.ts");
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task ClassesDeclaredInsideFunctionsAreRejected(bool reversed)
    {
        using var p = new Project()
            .Add("a.ts", "export function fa(): number { class L { n = 1; get(): number { return this.n; } } return new L().get(); }")
            .Add("b.ts", "export function fb(): number { class L { n = 2; get(): number { return this.n; } } return new L().get(); }");
        await RejectedAsync(p, reversed, "L", "a.ts", "b.ts");
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task LocalClassSharingNameWithOtherModulesTopLevelClassIsRejected(bool reversed)
    {
        using var p = new Project()
            .Add("a.ts", "export class K { n = 1; }")
            .Add("b.ts", "export function fb(): number { class K { n = 2; } return new K().n; }");
        await RejectedAsync(p, reversed, "K", "a.ts", "b.ts");
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task InterfaceImplementersWithTheSameNameAreRejected(bool reversed)
    {
        using var p = new Project()
            .Add("i.ts", "export interface I { g(): number }")
            .Add("a.ts", "import { I } from \"./i\"; export class S implements I { g(): number { return 1; } }")
            .Add("b.ts", "import { I } from \"./i\"; export class S implements I { g(): number { return 2; } }");
        await RejectedAsync(p, reversed, "S", "a.ts", "b.ts");
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task ModulesWhoseIdsDifferOnlyInPunctuationAreBothNamed(bool reversed)
    {
        using var p = new Project()
            .Add("a_b.ts", "export class Box { get(): number { return 1; } }")
            .Add("a.b.ts", "export class Box { get(): number { return 2; } }");
        await RejectedAsync(p, reversed, "Box", "a_b.ts", "a.b.ts");
    }

    [Fact]
    public async Task DiagnosticListsTheClassAndBothPathsInOneMessage()
    {
        using var p = new Project()
            .Add("sub/alpha.ts", "export class Box { get(): number { return 1; } }")
            .Add("beta.ts", "export class Box { get(): number { return 2; } }");
        var message = await RejectedAsync(p, false, "Box", Path.Combine("sub", "alpha.ts"), "beta.ts");
        Assert.Contains("not supported", message);
    }

    // ---- not rejected -------------------------------------------------

    [Theory, MemberData(nameof(BothOrders))]
    public async Task DistinctClassNamesAndSingleDeclarationsAreUnaffected(bool reversed)
    {
        using var p = new Project()
            .Add("a.ts", "export class BoxA { get(): number { return 1; } }")
            .Add("b.ts", "export class BoxB { get(): number { return 2; } }")
            .Add("app.ts", """
                import { BoxA } from "./a";
                import { BoxB } from "./b";
                export function run(): string { return "" + new BoxA().get() + new BoxB().get(); }
                """);
        Assert.Equal("12", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task EmptyClassesWithTheSameNameAreNotRejected(bool reversed)
    {
        using var p = new Project()
            .Add("a.ts", "export class Marker {}")
            .Add("b.ts", "export class Marker {}")
            .Add("app.ts", "export function run(): string { return \"ok\"; }");
        Assert.Equal("ok", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task SameNamedFunctionsAreStillLinkedByTheFunctionRenamer(bool reversed)
    {
        using var p = new Project()
            .Add("a.ts", "export function make(): number { return 1; }")
            .Add("b.ts", "export function make(): number { return 2; }")
            .Add("app.ts", """
                import { make as a } from "./a";
                import { make as b } from "./b";
                export function run(): string { return "" + a() + b(); }
                """);
        Assert.Equal("12", await RunAsync(p, reversed));
    }

    [Fact]
    public async Task SameNamedOrdinaryErrorSubclassesKeepTheirGc15Identity()
    {
        using var p = new Project()
            .Add("first.ts", "class Notice extends Error { constructor() { super(\"one\"); } } export function left(): string { return new Notice().message; }")
            .Add("second.ts", "class Notice extends Error { constructor() { super(\"two\"); } } export function right(): string { return new Notice().message; }")
            .Add("app.ts", """
                import { left } from "./first";
                import { right } from "./second";
                export function run(): string { return left() + "/" + right(); }
                """);
        Assert.Equal("one/two", await RunAsync(p, false));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task SameNamedUint8ArrayLengthClassesKeepTheirProofLinkIdentity(bool reversed)
    {
        using var p = new Project()
            .Add("first.ts", """
                class Parent { get length(): number { return 1; } }
                class Child extends Parent {}
                export function first(): Uint8Array { return new Uint8Array(new Child()); }
                """)
            .Add("second.ts", """
                class Parent { get length(): number { return 2; } }
                class Child extends Parent {}
                export function second(): Uint8Array { return new Uint8Array(new Child()); }
                """);
        await using var runtime = await p.Builder(reversed).BuildAsync();
        Assert.NotNull(runtime.Invoke("first"));
        Assert.NotNull(runtime.Invoke("second"));
    }

    // RT-54: same-named empty classes with different bases used to fail only at the first invocation
    // (BytecodeVerificationException from the linker); they are now rejected by BuildAsync.
    [Theory, MemberData(nameof(BothOrders))]
    public async Task EmptyClassesWithDifferentBasesAreRejectedAtBuild(bool reversed)
    {
        using var p = new Project()
            .Add("a.ts", "export class E extends Error {}")
            .Add("b.ts", "export class E {}")
            .Add("app.ts", "export function run(): string { return \"ok\"; }");
        var failure = await Assert.ThrowsAsync<TypeSharp.VM.Bytecode.BytecodeVerificationException>(() => p.Builder(reversed).BuildAsync());
        Assert.Contains("'E'", failure.Message);
        Assert.Contains("different base classes", failure.Message);
        Assert.Contains("a.ts", failure.Message);
        Assert.Contains("b.ts", failure.Message);
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task EmptyClassesWithTheSameBaseAreStillAccepted(bool reversed)
    {
        using var p = new Project()
            .Add("a.ts", "export class Base {} export class E extends Base {}")
            .Add("b.ts", "export class Base {} export class E extends Base {}")
            .Add("app.ts", "export function run(): string { return \"ok\"; }");
        Assert.Equal("ok", await RunAsync(p, reversed));
    }

    // The existing member-conflict diagnostic keeps precedence (message and exception type) when both problems exist.
    [Theory, MemberData(nameof(BothOrders))]
    public async Task MemberConflictKeepsPrecedenceOverTheLineageCheck(bool reversed)
    {
        using var p = new Project()
            .Add("a.ts", "export class E extends TypeError { m(): number { return 1; } }")
            .Add("b.ts", "export class E extends RangeError { m(): number { return 2; } }")
            .Add("app.ts", "export function run(): string { return \"ok\"; }");
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => p.Builder(reversed).BuildAsync());
        Assert.Contains("'E'", failure.Message);
        Assert.Contains("members in different modules", failure.Message);
    }
}
