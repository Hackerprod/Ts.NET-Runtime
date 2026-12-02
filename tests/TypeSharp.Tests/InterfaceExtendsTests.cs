using Xunit;

namespace TypeSharp.Tests;

// RT-08: `interface B extends A, C<T>` records the bases; consumers already walk ExtendedInterfaces.
public sealed class InterfaceExtendsTests
{
    private const string Decl = """
        interface A { a(): number }
        interface B extends A { b(x: number): number }
        """;

    [Fact]
    public async Task ClassInstanceSatisfiesInheritedMembers()
    {
        Assert.Equal("12", await Rt08Harness.Run<string>(Decl + """

            class C implements B {
                a(): number { return 1; }
                b(x: number): number { return x; }
            }
            export function main(): string {
                const b: B = new C();
                return "" + b.a() + b.b(2);
            }
            """));
    }

    [Fact]
    public async Task ObjectLiteralWithMethodsAssignsToExtendingInterface()
    {
        Assert.Equal("5", await Rt08Harness.Run<string>(Decl + """

            export function main(): string {
                const b: B = { a() { return 2; }, b(x) { return x + 1; } };
                return "" + (b.a() + b.b(2));
            }
            """));
    }

    [Fact]
    public void MissingInheritedMemberIsADiagnostic()
    {
        var errors = Rt08Harness.Errors(Decl + """

            class C { b(x: number): number { return x; } }
            const b: B = new C();
            """);
        Assert.NotEmpty(errors);
        errors = Rt08Harness.Errors(Decl + """

            const b: B = { b(x: number) { return x; } };
            """);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public async Task MultipleBasesAndInheritedPropertiesAndOptionalMethods()
    {
        Assert.Equal("3,4,-1", await Rt08Harness.Run<string>("""
            interface P { id: number }
            interface Q { name?(): string; close?(): number }
            interface R extends P, Q { n(): number }
            export function main(): string {
                const r: R = { id: 3, n() { return 4; } };
                const c = r.close ? r.close() : -1;
                return "" + r.id + "," + r.n() + "," + c;
            }
            """));
    }

    [Fact]
    public async Task OwnMemberOverridesBaseAndGenericBase()
    {
        Assert.Equal("9,7", await Rt08Harness.Run<string>("""
            interface A { v(): number }
            interface B extends A { v(): number }
            interface Box<T> { get(): T }
            interface NumBox extends Box<number> { extra(): number }
            export function main(): string {
                const b: B = { v() { return 9; } };
                const n: NumBox = { get() { return 7; }, extra() { return 0; } };
                return "" + b.v() + "," + n.get();
            }
            """));
    }

    [Fact]
    public void InheritanceCycleAndNonInterfaceBaseAreDiagnosed()
    {
        var cycle = Rt08Harness.Errors("""
            interface A extends B { a(): number }
            interface B extends A { b(): number }
            """);
        Assert.Single(cycle);
        Assert.Contains("circularly extends itself", cycle[0]);
        var self = Rt08Harness.Errors("interface A extends A { a(): number }");
        Assert.Single(self);
        Assert.Contains("circularly extends itself", self[0]);
        var notInterface = Rt08Harness.Errors("""
            class K { }
            interface A extends K { a(): number }
            """);
        Assert.Single(notInterface);
        Assert.Contains("can only extend an interface", notInterface[0]);
    }
}
