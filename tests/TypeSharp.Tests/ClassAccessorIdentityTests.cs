using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-87: the runtime finds accessors by class name, so names of classes with accessors are unique
// and an accessor never shares its name with a field or method of the same hierarchy.
public sealed class ClassAccessorIdentityTests
{
    private const string Getter = "get x(): number { return 42; } set v(n: number) { }";

    [Theory]
    [InlineData("export class C {}")]
    [InlineData("export class C { x?: number; }")]
    [InlineData("class Base {} export class C extends Base {}")]
    [InlineData("export function f(): void { class C {} new C(); }")]
    public async Task AccessorClassNameDeclaredInAnotherModuleIsRejected(string other)
    {
        var error = await BuildErrorAsync(
            ("a.ts", other),
            ("app.ts", "class C { " + Getter + " } export function run(): string { return \"\" + new C().x; }"));
        Assert.Contains("Class 'C' is declared more than once", error);
    }

    [Theory]
    [InlineData("function f(): void { class C { get x(): number { return 1; } } } function g(): void { class C {} }")]
    [InlineData("class B { get x(): number { return 1; } } class C extends B {} function g(): void { class C {} }")]
    public async Task AccessorClassNameRepeatedInOneModuleIsRejected(string source)
    {
        var error = await BuildErrorAsync(("app.ts", source + " export function run(): string { return \"\"; }"));
        Assert.Contains("Class 'C' is declared more than once", error);
    }

    [Theory]
    [InlineData("Object")]
    [InlineData("TypeError")]
    public async Task AccessorClassCannotTakeABuiltinName(string name)
    {
        var error = await BuildErrorAsync(("app.ts",
            "class " + name + " { get zz(): number { return 42; } } export function run(): string { return \"\"; }"));
        Assert.Contains($"Class '{name}' has instance accessors and takes the name of a built-in", error);
    }

    [Theory]
    [InlineData("class C { get x(): number { return 1; } x = 5; }")]
    [InlineData("class C { x = 5; set x(v: number) { } }")]
    [InlineData("class C { get x(): number { return 1; } constructor(public x: number) { } }")]
    [InlineData("class C { get x(): number { return 1; } x(): number { return 2; } }")]
    [InlineData("class B { get x(): number { return 1; } } class C extends B { x = 5; }")]
    [InlineData("class B { get x(): number { return 1; } } class C extends B { constructor(public x: number) { super(); } }")]
    [InlineData("class B { x = 5; } class C extends B { get x(): number { return 1; } }")]
    [InlineData("class B { get m(): string { return \"\"; } } class C extends B { m(): void { } }")]
    [InlineData("class B { m(): void { } } class C extends B { get m(): string { return \"\"; } }")]
    [InlineData("class A { get x(): number { return 1; } } class B extends A { } class C extends B { x = 5; }")]
    public async Task AccessorAndFieldOrMethodOfTheSameNameAreRejected(string source)
    {
        var error = await BuildErrorAsync(("app.ts", source + " export function run(): string { return \"\"; }"));
        Assert.NotNull(error);
        Assert.Matches("both as an accessor and as a|cannot redeclare the", error);
    }

    [Theory]
    [InlineData("abstract class B { abstract x: number; } class C extends B { get x(): number { return 1; } }", "1")]
    [InlineData("class C { #x = 7; get x(): number { return this.#x; } }", "7")]
    [InlineData("class C { static x = 3; get x(): number { return C.x; } }", "3")]
    [InlineData("class C extends Error { get x(): number { return 4; } get message(): string { return \"m\"; } }", "4")]
    [InlineData("class B { get x(): number { return 1; } } class C extends B { get x(): number { return 2; } }", "2")]
    public async Task DistinctDeclarationsStayLegal(string source, string expected)
    {
        Assert.Equal(expected, await RunAsync(("app.ts",
            source + " export function run(): string { return \"\" + new C().x; }")));
    }

    [Fact]
    public async Task SameNamedEmptyClassesWithoutAccessorsStayLegal()
    {
        Assert.Equal("ok", await RunAsync(
            ("a.ts", "export class C {}"),
            ("app.ts", "class C {} export function run(): string { new C(); return \"ok\"; }")));
    }

    [Fact]
    public async Task AnonymousAccessorClassesOfTwoModulesKeepTheirOwnAccessors()
    {
        Assert.Equal("1,2", await RunAsync(
            ("a.ts", "const A = class { get x(): number { return 1; } }; export function fa(): number { return new A().x; }"),
            ("app.ts", """
                import { fa } from "./a";
                const B = class { get x(): number { return 2; } };
                export function run(): string { return "" + fa() + "," + new B().x; }
                """)));
    }
}
