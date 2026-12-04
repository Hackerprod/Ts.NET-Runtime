using TypeSharp.Hosting.Compilation;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97: a field stands for an interface or abstract method only where tsc takes it. Every expected
// value is the output of Node over the JavaScript of a program that tsc accepts, and every rejected
// program is one tsc rejects or one the rule cannot compare.
public sealed class FieldImplementsTests
{
    private const string Types = """
        class B { b: number = 1; }
        class E extends B { e: string = "e"; }
        function make(): B { return new B(); }

        """;

    // The result type of a call tells which signature of the overload set it selected.
    private static string Overloads(string declarations, string first, string second, string argument = "new D()") =>
        Types + declarations + $$"""

        function f({{first}}): string;
        function f({{second}}): number;
        function f(a: any, b?: any): any { return "second"; }
        export function run(): string { const r: string = f({{argument}}); return r; }
        """;

    [Theory]
    // Fields that do not fit the method: the class stays what it was, and takes its own signature.
    [InlineData("name = \"bob\";")]
    [InlineData("name = 5;")]
    [InlineData("name = false;")]
    [InlineData("name = null;")]
    [InlineData("name = () => 1;")]
    [InlineData("name = (): number => 1;")]
    [InlineData("name = (a: number): string => \"a\";")]
    [InlineData("name: () => void = () => {};")]
    [InlineData("name: (a: number) => string = (a: number): string => \"a\";")]
    [InlineData("run = false;")]
    public async Task AFieldThatDoesNotFitLeavesTheOverload(string field)
    {
        var method = field.StartsWith("run") ? "run(): void" : "name(): string";
        var source = Overloads($"interface Named {{ {method}; }} class D {{ {field} }}", "a: D", "a: Named");
        Assert.Equal("second", await RunAsync(("app.ts", source)));
        var swapped = Types + $$"""
            interface Named { {{method}}; } class D { {{field}} }
            function f(a: Named): number;
            function f(a: D): string;
            function f(a: any): any { return "second"; }
            export function run(): string { const r: string = f(new D()); return r; }
            """;
        Assert.Equal("second", await RunAsync(("app.ts", swapped)));
    }

    [Theory]
    // The class fits the interface, but it is not what tsc selects first, or another member or
    // argument does not fit: the later signature stays selected.
    [InlineData("interface I { m(): string; k?: number } class D { m = (): string => \"x\"; }", "a: I", "a: D", "new D()")]
    [InlineData("interface I { m(): string } class D { m: any = () => \"x\"; }", "a: I", "a: D", "new D()")]
    [InlineData("interface I { m(): E } class D { m: () => any = () => 1; }", "a: I", "a: D", "new D()")]
    [InlineData("interface I { m(): string; p: E } class D { m = (): string => \"x\"; p: B = new B(); }", "a: I", "a: D", "new D()")]
    [InlineData("interface I { m(): string; n(): E } class D { m = (): string => \"x\"; n(): B { return new B(); } }", "a: I", "a: D", "new D()")]
    [InlineData("interface I { m(): string; q: string | null } class D { m = (): string => \"x\"; q: string | undefined = \"q\"; }", "a: I", "a: D", "new D()")]
    [InlineData("interface I { m(): string; q: string | undefined } class D { m = (): string => \"x\"; q?: string; }", "a: I", "a: D", "new D()")]
    [InlineData("interface K { z?: number } interface I { m(): string; p: K } class Q { y: number = 1; } class D { m = (): string => \"x\"; p: Q = new Q(); }", "a: I", "a: D", "new D()")]
    [InlineData("interface I { [k: string]: number; m(): string } class D { m = (): string => \"x\"; }", "a: I", "a: D", "new D()")]
    [InlineData("type G<T> = number; interface I { m(): G<string> } class D { m = (): string => \"x\"; }", "a: I", "a: D", "new D()")]
    [InlineData("interface I<T> { m(a: T): T } class D { m = (a: string): string => a; }", "a: I<number>", "a: D", "new D()")]
    [InlineData("interface I { m<U>(a: U): U } class D { m = (a: string): string => a; }", "a: I", "a: D", "new D()")]
    [InlineData("interface I { m(): J } interface J { n(): I; k(): string } class D { m = (): Q => new Q(); } class Q { n = (): D => new D(); k = (): number => 1; }", "a: I", "a: D", "new D()")]
    [InlineData("interface I { m(): string } class A { m: () => string = (): string => \"a\"; } class D extends A { m: any = 5; }", "a: I", "a: D", "new D()")]
    [InlineData("interface I { m(): string } class D { m = (): string => \"x\"; }", "a: I, b: E", "a: D, b: B", "new D(), new B()")]
    [InlineData("interface I { m(): string } class D { m = (): string => \"x\"; }", "a: I, b: \"q\"", "a: D, b: string", "new D(), make().b + \"\"")]
    public async Task TheLaterSignatureStaysSelected(string declarations, string first, string second, string argument)
    {
        var source = Types + declarations + $$"""

            function f({{first}}): number;
            function f({{second}}): string;
            function f(a: any, b?: any): any { return "second"; }
            export function run(): string { const r: string = f({{argument}}); return r; }
            """;
        Assert.Equal("second", await RunAsync(("app.ts", source)));
    }

    [Theory]
    // A field that fits: the first signature is selected, as in tsc.
    [InlineData("interface I { m(): string } class D { m = (): string => \"x\"; }", "a: I", "a: D", "new D()")]
    [InlineData("interface I { m(): string; n: number; s: string } class D { m = () => \"x\"; n = 1; s = \"s\"; }", "a: I", "a: D", "new D()")]
    [InlineData("interface I { next(): I } class D { next: () => D = (): D => this; }", "a: I", "a: D", "new D()")]
    [InlineData("interface I { m(): string } class D { m = (): string => \"x\"; }", "a: I, b: B", "a: D, b: B", "new D(), new E()")]
    [InlineData("interface I { m(): string } class D { m = (): string => \"x\"; }", "a: I, b: number", "a: D, b: number", "new D(), 1")]
    // The only signature that fits, though the class is not a subtype of its parameter.
    [InlineData("interface I { m(): string; k?: number } class D { m = (): string => \"x\"; }", "a: I", "a: number", "new D()")]
    [InlineData("interface I { m(): string } class D { m: any = () => \"x\"; }", "a: I", "a: number", "new D()")]
    public async Task TheFirstSignatureIsSelected(string declarations, string first, string second, string argument) =>
        Assert.Equal("second", await RunAsync(("app.ts", Overloads(declarations, first, second, argument))));

    [Theory]
    [InlineData("interface I { m(): string } class D { m = (): string => \"ok\"; }", "i.m()")]
    [InlineData("interface I { m(): string } class D { m = () => \"ok\"; }", "i.m()")]
    [InlineData("interface I { m(): string } class D { m = function (): string { return \"ok\"; }; }", "i.m()")]
    [InlineData("interface I { m(): string } class D { m: () => string = () => \"ok\"; }", "i.m()")]
    [InlineData("interface I { m(a: number): string } class D { m: (a: number) => string = a => \"ok\"; }", "i.m(1)")]
    [InlineData("interface I { m(a: E): string } class D { m = (a: B): string => \"ok\"; }", "i.m(new E())")]
    [InlineData("interface I { m(): B } class D { m = (): E => new E(); }", "i.m().b === 1 ? \"ok\" : \"no\"")]
    [InlineData("interface I { m(a: number, b: string): string } class D { m = (): string => \"ok\"; }", "i.m(1, \"b\")")]
    [InlineData("interface I { m(a?: number): string } class D { m = (a?: number): string => \"ok\"; }", "i.m()")]
    [InlineData("interface I { m(): string | null } class D { m = (): string => \"ok\"; }", "i.m()!")]
    [InlineData("interface I { m(): void } class D { m = () => { }; }", "(i.m(), \"ok\")")]
    [InlineData("interface I { m(): string } class D { constructor(readonly m: () => string = () => \"ok\") {} }", "i.m()")]
    [InlineData("interface I { m(): string } class A { readonly m = (): string => \"ok\"; } class D extends A {}", "i.m()")]
    public async Task AFittingFieldImplementsBoth(string declarations, string call)
    {
        var source = Types + declarations + $"\nexport function run(): string {{ const i: I = new D(); return {call}; }}";
        Assert.Equal("ok", await RunAsync(("app.ts", source)));
        var asAbstract = Types + declarations.Replace("interface I { ", "abstract class I { abstract ")
            .Replace("class D {", "class D extends I {").Replace("class A {", "class A extends I {")
            .Replace("constructor(readonly m: () => string = () => \"ok\") {}",
                "constructor(readonly m: () => string = () => \"ok\") { super(); }") +
            $"\nexport function run(): string {{ const i: I = new D(); return {call}; }}";
        Assert.Equal("ok", await RunAsync(("app.ts", asAbstract)));
    }

    [Theory]
    // tsc rejects each of these.
    [InlineData("m(): E", "m: () => B = (): B => new B();")]
    [InlineData("m(): E", "m: () => E = (): B => new B();")]
    [InlineData("m(): E", "m: () => E = make;")]
    [InlineData("m(a: B): void", "m: (a: B) => void = (a: E): void => {};")]
    [InlineData("m(): string", "m: (a: string) => string = (a: string): string => a;")]
    [InlineData("m(a: number): string", "m = (a: string): string => a;")]
    [InlineData("m(): string", "m = 5;")]
    [InlineData("m(): string", "m = null;")]
    [InlineData("m(): string", "m = () => 1;")]
    [InlineData("m(): string", "m = (a: string): string => a;")]
    [InlineData("m(): string", "m?: () => string;")]
    [InlineData("m(): string", "private m = (): string => \"p\";")]
    [InlineData("m(): string | undefined", "m = (): string | null => null;")]
    [InlineData("m(a?: number): string", "m = (a: string): string => a;")]
    [InlineData("m(): \"x\"", "m = () => \"x\";")]
    // The rule cannot compare these, or takes the parameters in one direction only.
    [InlineData("m(a: B): void", "m = (a: E): void => {};")]
    [InlineData("m(): string", "m = make;")]
    [InlineData("m(): string", "m = () => { return \"x\"; };")]
    [InlineData("m(a: string): string", "m = (a: string) => a;")]
    public async Task AnUnfitFieldImplementsNeither(string method, string field)
    {
        var asInterface = Types + $"interface I {{ {method}; }} class D {{ {field} }}\n" +
            "export function run(): string { const i: I = new D(); return \"\"; }";
        Assert.Contains("cannot assign", await BuildErrorAsync(("app.ts", asInterface)));
        var asAbstract = Types + $"abstract class I {{ abstract {method}; }} class D extends I {{ {field} }}\n" +
            "export function run(): string { return \"\"; }";
        Assert.Contains("must implement abstract method 'm'", await BuildErrorAsync(("app.ts", asAbstract)));
    }

    [Fact]
    public async Task AFieldBelowAnImplementingMethodImplementsNothing() =>
        Assert.Contains("must implement abstract method 'm'", await BuildErrorAsync(("app.ts", """
            abstract class S { abstract m(): string; }
            class M extends S { m(): string { return "M"; } }
            class D extends M { m = 5; }
            export function run(): string { return ""; }
            """)));

    [Fact]
    public async Task AFieldFitsAcrossModules() => Assert.Equal("d2c", await RunAsync(
        ("base.ts", """
            export class V { v: number = 2; }
            export interface I { k: V; m(v: V): string }
            export abstract class A { abstract m(): string; }
            """),
        ("impl.ts", """
            import { V, A } from "./base";
            export class D { k: V = new V(); m = (v: V): string => "d" + v.v; }
            export class C extends A { m = (): string => "c"; }
            """),
        ("app.ts", """
            import { I, A } from "./base";
            import { D, C } from "./impl";
            export function run(): string { const i: I = new D(); const a: A = new C(); return i.m(i.k) + a.m(); }
            """)));

    // A local class named as an imported base shares its type: its field is not the base's. The
    // runtime refuses to link the two classes, so only the compilation is asked.
    [Fact]
    public void AMethodOverAnImportedMethodWithALocalHomonym()
    {
        var dir = Directory.CreateTempSubdirectory("ts-rt97-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "base.ts"), "export class B { m(): string { return \"B\"; } }");
            File.WriteAllText(Path.Combine(dir.FullName, "app.ts"), """
                import { B } from "./base";
                function f(): string { class B { m: string = "x"; } return new B().m; }
                class D extends B { m(): string { return "D"; } }
                export function run(): string { return f() + new D().m(); }
                """);
            var compilation = new TypeScriptCompilation(dir.FullName);
            foreach (var file in Directory.GetFiles(dir.FullName, "*.ts"))
                compilation.AddSourceFile(file);
            compilation.Compile();
            Assert.False(compilation.Diagnostics.HasErrors);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    // RT-93: tsc reports TS2321 here too; the stack used to overflow, which ends the process.
    [Fact]
    public async Task ATooDeepComparisonIsAnError()
    {
        const int count = 150;
        var source = new System.Text.StringBuilder();
        for (int i = 0; i < count; i++)
        {
            string I(int k) => "I" + (i + k) % count;
            string C(int k) => "C" + (i + k) % count;
            var last = i == count - 1;
            source.Append($"interface {I(0)} {{ a(): {I(1)} | {I(2)}; b(): {I(3)} | {I(1)}; c(): {I(2)}" +
                (last ? "; k: string }\n" : " }\n"));
            source.Append($"class {C(0)} {{ a(): {C(1)} {{ return new {C(1)}(); }} " +
                $"b(): {C(2)} {{ return new {C(2)}(); }} c(): {C(3)} {{ return new {C(3)}(); }}" +
                (last ? " k: string = \"s\"; }\n" : " }\n"));
        }
        source.Append("export function run(): string { const x: I0 = new C0(); return \"\"; }");
        Assert.Contains("Excessive stack depth", await BuildErrorAsync(("app.ts", source.ToString())));
    }
}
