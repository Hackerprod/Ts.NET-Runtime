using Xunit;

namespace TypeSharp.Tests;

// RT-38: `interface C extends B<number>` substitutes the base type arguments into inherited members.
public sealed class GenericInterfaceExtendsTests
{
    private const string Decl = """
        interface B<T> { b(): T; v: T }
        interface C extends B<number> { c(): string }
        """;

    [Fact]
    public async Task InheritedMembersUseBaseArguments()
    {
        Assert.Equal("42,8,s", await Rt08Harness.Run<string>(Decl + """

            function f(c: C): number { return c.b() + 1; }
            export function main(): string {
                const c: C = { b: () => 41, v: 7, c: () => "s" };
                return "" + f(c) + "," + (c.v + 1) + "," + c.c();
            }
            """));
        Assert.Empty(Rt08Harness.Errors(Decl + """

            function f(c: C): number { return c.b() + 1; }
            """));
    }

    [Fact]
    public async Task ChainOfThreeComposesArguments()
    {
        const string chain = """
            interface B<T> { b(): T }
            interface D<U> extends B<U[]> { d: U }
            interface E extends D<string> { }
            """;
        Assert.Equal("xq", await Rt08Harness.Run<string>(chain + """

            export function main(): string {
                const e: E = { b: () => ["x"], d: "q" };
                return e.b()[0] + e.d;
            }
            """));
        var errors = Rt08Harness.Errors(chain + """

            function f(e: E): number { return e.b()[0] + 1; }
            """);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public async Task TypeParameterPassthroughStillWorks()
    {
        Assert.Equal("3", await Rt08Harness.Run<string>("""
            interface B<T> { b(): T }
            interface F<T> extends B<T> { }
            export function main(): string {
                const f: F<number> = { b: () => 2 };
                return "" + (f.b() + 1);
            }
            """));
    }

    [Fact]
    public void WrongInheritedMemberTypeIsReported()
    {
        var errors = Rt08Harness.Errors(Decl + """

            const bad: C = { v: "no", b: () => 1, c: () => "z" };
            """);
        Assert.Contains(errors, e => e.Contains("Property 'v': cannot assign") && e.Contains("to 'number'"));
        errors = Rt08Harness.Errors(Decl + """

            function f(c: C): number { return c.v.length; }
            """);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void MissingInheritedMemberThroughGenericBaseIsReported()
    {
        var errors = Rt08Harness.Errors(Decl + """

            const c: C = { c: () => "s" };
            """);
        Assert.Contains(errors, e => e.Contains("'v'") || e.Contains("'b'"));
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void InheritedMethodParametersAreSubstituted()
    {
        const string decl = """
            interface B<T> { put(x: T): void }
            interface C extends B<string> { }
            """;
        Assert.NotEmpty(Rt08Harness.Errors(decl + "\nfunction f(c: C): void { c.put(1); }"));
        Assert.Empty(Rt08Harness.Errors(decl + "\nfunction f(c: C): void { c.put(\"a\"); }"));
    }

    [Fact]
    public async Task LiteralMethodsGetContextualTypesFromInheritedGenericMethod()
    {
        Assert.Equal("6,3", await Rt08Harness.Run<string>("""
            interface B<T> { put(x: T): number; get(): T }
            interface C extends B<number> { }
            export function main(): string {
                const c: C = { put(x) { return x + 1; }, get: () => 3 };
                return "" + c.put(5) + "," + c.get();
            }
            """));
    }

    [Fact]
    public async Task KeyofIncludesInheritedKeys()
    {
        Assert.Equal("v", await Rt08Harness.Run<string>(Decl + """

            export function main(): string {
                const k: keyof C = "v";
                return k;
            }
            """));
    }

    [Fact]
    public async Task DefaultTypeArgumentFillsMissingBaseArgument()
    {
        Assert.Equal("5", await Rt08Harness.Run<string>("""
            interface Df<T = number> { v: T }
            interface E extends Df { }
            export function main(): string {
                const e: E = { v: 4 };
                return "" + (e.v + 1);
            }
            """));
        Assert.NotEmpty(Rt08Harness.Errors("""
            interface Df<T = number> { v: T }
            interface E extends Df { }
            const e: E = { v: "x" };
            """));
    }

    [Fact]
    public void MethodTypeParameterShadowsBaseParameter()
    {
        const string decl = """
            interface B<T> { map<T>(x: T): T }
            interface C extends B<number> { }
            """;
        Assert.Empty(Rt08Harness.Errors(decl + "\nfunction f(c: C): string { return c.map<string>(\"a\"); }"));
    }

    [Fact]
    public void ReadonlyIsPreservedThroughGenericBase()
    {
        var errors = Rt08Harness.Errors("""
            interface B<T> { readonly v: T }
            interface C extends B<number> { }
            function f(c: C): void { c.v = 2; }
            """);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void ConflictingArgumentsOnTheSameBaseAreDiagnosed()
    {
        var errors = Rt08Harness.Errors("""
            interface A<T> { a: T }
            interface X extends A<string>, A<number> { }
            """);
        Assert.Contains(errors, e => e.Contains("cannot simultaneously extend types 'A<string>' and 'A<number>'"));
        errors = Rt08Harness.Errors("""
            interface A<T> { a: T }
            interface D1 extends A<string> { }
            interface D2 extends A<number> { }
            interface X extends D1, D2 { }
            """);
        Assert.Contains(errors, e => e.Contains("cannot simultaneously extend"));
    }

    [Fact]
    public void SameBaseArgumentsThroughTwoPathsIsFine()
    {
        Assert.Empty(Rt08Harness.Errors("""
            interface A<T> { a: T }
            interface D1 extends A<string> { }
            interface D2 extends A<string> { }
            interface X extends D1, D2 { }
            const x: X = { a: "s" };
            """));
    }

    [Fact]
    public void CycleAndNonInterfaceBaseDiagnosticsUnchanged()
    {
        Assert.Contains(Rt08Harness.Errors("""
            interface A<T> extends B<T> { }
            interface B<T> extends A<T> { }
            """), e => e.Contains("circularly extends"));
        Assert.Contains(Rt08Harness.Errors("""
            class K<T> { }
            interface I extends K<number> { }
            """), e => e.Contains("can only extend an interface"));
    }

    [Fact]
    public async Task ClassInstanceSatisfiesSubstitutedInterface()
    {
        Assert.Equal("43", await Rt08Harness.Run<string>(Decl + """

            class Impl implements C {
                v: number = 1;
                b(): number { return 42; }
                c(): string { return "s"; }
            }
            export function main(): string {
                const c: C = new Impl();
                return "" + (c.b() + 1);
            }
            """));
    }
}
