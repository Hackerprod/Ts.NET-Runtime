using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97: a field implements neither an interface method nor an abstract method, also where
// TypeScript takes it, so overloads are selected as if the class lacked the method.
public sealed class FieldDoesNotImplementTests
{
    [Theory]
    [InlineData("m(): string", "m = (): string => \"x\";")]
    [InlineData("m(): string", "m = () => \"x\";")]
    [InlineData("m(): string", "m: () => string = () => \"x\";")]
    [InlineData("m(): string", "m: any = () => \"x\";")]
    [InlineData("m(): string", "constructor(public m: () => string = () => \"x\") { SUPER }")]
    [InlineData("m(): string", "m = 5;")]
    [InlineData("m(): E", "m: () => B = (): B => new B();")]
    [InlineData("m(): E", "m: () => E = (): E => make();")]
    [InlineData("m(): string", "m: (a: string) => string = (a: string): string => a;")]
    public async Task AFieldImplementsNeither(string method, string field)
    {
        const string types = "class B { b: number = 1; } class E extends B { e: string = \"e\"; } " +
            "function make(): B { return new B(); }\n";
        var asInterface = types + $"interface I {{ {method}; }} class D {{ {field.Replace("SUPER", "")} }}\n" +
            "export function run(): string { const i: I = new D(); return \"\"; }";
        Assert.Contains("cannot assign D to I", await BuildErrorAsync(("app.ts", asInterface)));
        var asAbstract = types + $"abstract class I {{ abstract {method}; }} class D extends I {{ " +
            $"{field.Replace("SUPER", "super();")} }}\nexport function run(): string {{ return \"\"; }}";
        Assert.Contains("must implement abstract method 'm'", await BuildErrorAsync(("app.ts", asAbstract)));
    }

    // A concrete class declares each inherited abstract method itself.
    [Theory]
    [InlineData("class D extends M {}")]
    [InlineData("class D extends M { m = (): string => \"D\"; }")]
    public async Task AnAbstractMethodImplementedBetweenDoesNotCount(string subclass) =>
        Assert.Contains("Class 'D' must implement abstract method 'm'", await BuildErrorAsync(("app.ts", $$"""
            abstract class S { abstract m(): string; }
            class M extends S { m(): string { return "M"; } }
            {{subclass}}
            export function run(): string { return ""; }
            """)));

    // The result type of the call tells that the first signature was selected.
    [Theory]
    [InlineData("class D { m: any = (): string => \"x\"; }", "x: I | D", "new D()")]
    [InlineData("class D { m: () => string = (): string => \"x\"; }", "x: I | D, y: string | null", "new D(), \"k\"")]
    [InlineData("interface O { a: number } class D { m: () => string = (): string => \"x\"; }", "x: I | D, y: O", "new D(), { a: 1 }")]
    [InlineData("interface Q { a: number } class P { a: number = 1; } class D { m: () => string = (): string => \"x\"; }", "x: I | D, y: Q", "new D(), new P()")]
    [InlineData("class P { a: number = 1; } class D { m: () => string = (): string => \"x\"; }", "x: I | D, y: P | null", "new D(), new P()")]
    [InlineData("interface K { k: number } class D { m: () => string = (): string => \"x\"; k: number = 1; }", "x: I | K, y: string | null", "new D(), \"z\"")]
    [InlineData("class D { m: () => string = (): string => \"x\"; n: any = 1; }", "x: I | D", "new D()")]
    public async Task AnArgumentThatFitsWithoutTheFieldKeepsItsOverload(string declarations, string parameters,
        string arguments) => Assert.Equal("s", await RunAsync(("app.ts", $$"""
            interface I { m(): string; n?: number }
            {{declarations}}
            function f({{parameters}}): string;
            function f(x: any, y?: any): number;
            function f(x: any, y?: any): any { return "s"; }
            export function run(): string { const r: string = f({{arguments}}); return r; }
            """)));

    // The class takes its own signature, whichever is written first.
    [Theory]
    [InlineData("m(): string", "m = (): string => \"x\";")]
    [InlineData("m(): string", "m: any = () => \"x\";")]
    [InlineData("m(): string", "m = \"bob\";")]
    [InlineData("m(): string", "m = 5;")]
    [InlineData("m(): string", "m = (): number => 1;")]
    [InlineData("m(a: number): string", "m = (a: string): string => a;")]
    [InlineData("m(): void", "m = false;")]
    public async Task AFieldNeverSelectsTheInterfaceOverload(string method, string field)
    {
        foreach (var (first, second) in new[] { ("a: I): number", "a: D): string"), ("a: D): string", "a: I): number") })
            Assert.Equal("second", await RunAsync(("app.ts", $$"""
                interface I { {{method}}; }
                class D { {{field}} }
                function f({{first}};
                function f({{second}};
                function f(a: any): any { return "second"; }
                export function run(): string { const r: string = f(new D()); return r; }
                """)));
    }
}
