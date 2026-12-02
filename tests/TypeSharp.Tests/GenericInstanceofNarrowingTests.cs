using Xunit;

namespace TypeSharp.Tests;

// RT-54: `x instanceof G` for a generic class G tests the class (type arguments are erased at run time), so it
// narrows `A | G<number>` to `G<number>` and `any`/`unknown` to `G<any>`.
public sealed class GenericInstanceofNarrowingTests
{
    private const string Decls = """
        class A { a: number = 1; }
        class G<T> { v: T; constructor(v: T) { this.v = v; } }
        class H<T> { w: T; constructor(w: T) { this.w = w; } }
        """;

    private static Task<string> Run(string body) =>
        Rt08Harness.Run<string>(Decls + "\n" + body);

    [Fact]
    public async Task UnionTrueAndElseBranches() =>
        Assert.Equal("g5|a1", await Run("""
            function f(x: A | G<number>): string { if (x instanceof G) { return 'g' + x.v; } else { return 'a' + x.a; } }
            export function main(): string { return f(new G<number>(5)) + '|' + f(new A()); }
            """));

    [Fact]
    public async Task EarlyExitNarrowsTheRest() =>
        Assert.Equal("5|1", await Run("""
            function f(x: A | G<number>): string { if (x instanceof A) { return '' + x.a; } return '' + x.v; }
            export function main(): string { return f(new G<number>(5)) + '|' + f(new A()); }
            """));

    [Fact]
    public async Task ConjunctionAndTernary() =>
        Assert.Equal("7|-", await Run("""
            function f(x: A | G<number>): string { return x instanceof G && x.v > 3 ? '' + x.v : '-'; }
            export function main(): string { return f(new G<number>(7)) + '|' + f(new A()); }
            """));

    [Fact]
    public async Task PropertyPathNarrowing() =>
        Assert.Equal("4|1", await Run("""
            class Box { item: A | G<number> = new A(); }
            function f(b: Box): string { if (b.item instanceof G) { return '' + b.item.v; } return '' + (b.item as A).a; }
            export function main(): string { const b = new Box(); const c = new Box(); c.item = new G<number>(4); return f(c) + '|' + f(b); }
            """));

    [Fact]
    public async Task AnyNarrowsToGenericOfAny() =>
        Assert.Equal("9|none", await Run("""
            function f(x: any): string { if (x instanceof G) { return '' + x.v; } return 'none'; }
            export function main(): string { return f(new G<number>(9)) + '|' + f(new A()); }
            """));

    [Fact]
    public async Task ErasedInstantiationsStayTogether() =>
        Assert.Equal("n3|sx", await Run("""
            function f(x: G<number> | G<string>): string { if (x instanceof G) { return typeof x.v === 'number' ? 'n' + x.v : 's' + x.v; } return 'else'; }
            export function main(): string { return f(new G<number>(3)) + '|' + f(new G<string>('x')); }
            """));

    [Fact]
    public async Task SiblingGenericClassesDoNotCrossNarrow() =>
        Assert.Equal("g1|h2", await Run("""
            function f(x: G<number> | H<number>): string { if (x instanceof G) { return 'g' + x.v; } return 'h' + x.w; }
            export function main(): string { return f(new G<number>(1)) + '|' + f(new H<number>(2)); }
            """));

    [Fact]
    public async Task NullableGenericUnion() =>
        Assert.Equal("6|null", await Run("""
            function f(x: G<number> | null): string { if (x instanceof G) { return '' + x.v; } return 'null'; }
            export function main(): string { return f(new G<number>(6)) + '|' + f(null); }
            """));

    [Fact]
    public async Task NonGenericTargetKeepsGenericSubclassMembers() =>
        Assert.Equal("a1|g2", await Run("""
            class Base { b: number = 1; }
            class Sub<T> extends Base { s: T; constructor(s: T) { super(); this.s = s; } }
            function f(x: Base | G<number>): string { if (x instanceof Base) { return 'a' + x.b; } return 'g' + x.v; }
            export function main(): string { return f(new Base()) + '|' + f(new G<number>(2)); }
            """));

    [Fact]
    public async Task WhileLoopNarrowing() =>
        Assert.Equal("12", await Run("""
            export function main(): string {
              const items: (A | G<number>)[] = [new G<number>(1), new A(), new G<number>(2)];
              let out = '';
              for (let i = 0; i < items.length; i++) { const it = items[i]; if (it instanceof G) { out += it.v; } }
              return out;
            }
            """));
}
