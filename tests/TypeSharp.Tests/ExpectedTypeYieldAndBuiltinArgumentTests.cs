using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Diagnostics;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Parser = TypeSharp.Syntax.Parser.Parser;

namespace TypeSharp.Tests;

public sealed class ExpectedTypeYieldAndBuiltinArgumentTests
{
    [Theory]
    [InlineData("Generator<[string, number]>")]
    [InlineData("Generator<[string, number], void, unknown>")]
    [InlineData("IterableIterator<[string, number]>")]
    [InlineData("Iterable<[string, number]>")]
    [InlineData("Iterator<[string, number]>")]
    public void YieldedTupleLiteralTakesTheDeclaredElementType(string returnType)
    {
        Assert.Equal("a1b2", Run($$"""
            function* g(): {{returnType}} { yield ["a", 1]; yield ["b", 2]; }
            export function main(): string { let s = ""; for (const [k, v] of g()) { s += k + v; } return s; }
            """));
    }

    [Fact]
    public void YieldedLiteralsReachNestedArraysObjectsBranchesAndUnions()
    {
        Assert.Equal("a1z0ab2an", Run("""
            function* g(c: boolean, x: [string, number] | null): Generator<[string, number]> {
                yield c ? ["a", 1] : ["b", 2];
                yield x || ["z", 0];
            }
            function* rows(): Generator<[string, number][]> { yield [["a", 1]]; }
            function* objs(): Generator<{ k: string; v: [string, number] }> { yield { k: "o", v: ["b", 2] }; }
            function* maybe(): Generator<[string, number] | null> { yield ["a", 1]; yield null; }
            export function main(): string {
                let s = "";
                for (const [k, v] of g(true, null)) { s += k + v; }
                for (const r of rows()) { s += r[0][0]; }
                for (const o of objs()) { s += o.v[0] + o.v[1]; }
                for (const m of maybe()) { s += m === null ? "n" : m[0]; }
                return s;
            }
            """));
    }

    [Theory]
    [InlineData("yield [1, \"a\"];", "Tuple position 1 has type '1', expected 'string'")]
    [InlineData("yield [\"a\"];", "Tuple literal arity mismatch: expected 2, got 1")]
    [InlineData("yield [\"a\", 1, 2];", "Tuple literal arity mismatch: expected 2, got 3")]
    [InlineData("yield true ? [\"a\", 1] : [\"b\", \"c\"];", "Tuple position 2 has type ''c'', expected 'number'")]
    public void WrongYieldedTupleLiteralIsRejected(string statement, string message)
    {
        Assert.Contains(Diagnostics($"function* g(): Generator<[string, number]> {{ {statement} }}"), d => d.Message == message);
    }

    [Fact]
    public void WrongYieldedObjectLiteralIsRejected()
    {
        Assert.Contains(Diagnostics("function* g(): Generator<{ a: number; b: string }> { yield { a: 1 }; }"), d => d.Message.Contains("missing"));
        Assert.Contains(Diagnostics("function* g(): Generator<{ a: number }> { yield { a: \"s\" }; }"), d => d.Message.Contains("cannot assign"));
    }

    [Fact]
    public void YieldWithoutAUsableAnnotationKeepsTheUntypedBinding()
    {
        Assert.Empty(Diagnostics("function* g(): Generator<number[]> { const a = [1, 2]; yield a; yield 3 as any; }"));
        Assert.Empty(Diagnostics("function* g(): Generator { yield [1, 2]; }"));
        Assert.Empty(Diagnostics("function* g(): Generator<{ a: number }> { const o = { a: 1 }; yield { ...o }; }"));
        Assert.Empty(Diagnostics("function Generator() { return 1; }\nfunction* g(): Generator<number[]> { yield [1]; }"));
    }

    [Fact]
    public void ANestedFunctionDoesNotInheritTheGeneratorYieldType()
    {
        Assert.Empty(Diagnostics("""
            function* g(): Generator<[string, number]> {
                const f = (): number[] => [1, 2];
                yield ["a", f().length];
            }
            """));
    }

    [Fact]
    public void EnumsAndSizedNumericsInTheYieldContextKeepTheUntypedBinding()
    {
        Assert.Equal("5", Run("""
            enum E { A, B }
            function* g(): Generator<E[]> { yield [E.A, E.B]; }
            function* h(): Generator<float32[]> { yield [1, 2]; }
            function* o(): Generator<{ k: E }> { yield { k: E.A }; }
            export function main(): string {
                let n = 0;
                for (const x of g()) { n += x.length; }
                for (const x of h()) { n += x.length; }
                for (const x of o()) { n += 1; }
                return String(n);
            }
            """));
    }

    [Fact]
    public void AYieldedLiteralWithASpreadKeepsTheUntypedBinding()
    {
        Assert.Equal("1", Run("""
            function* g(): Generator<[number, number, number]> { const xs = [1, 2]; yield [...xs, 3]; }
            export function main(): string {
                let n = 0;
                for (const t of g()) { n += 1; }
                return String(n);
            }
            """));
    }

    [Fact]
    public void ArrayMembersGiveTheirElementTypeToFreshLiterals()
    {
        Assert.Equal("zyaf4|-1|p", Run("""
            export function main(): string {
                const l: [string, number][] = [];
                l.push(["a", 1], ["b", 2]);
                l.unshift(["z", 0]);
                l.splice(1, 0, ["y", 9]);
                l.fill(["f", 5], 3, 4);
                const objs: { k: string; v: [string, number] }[] = [];
                objs.push({ k: "o", v: ["p", 1] });
                return l[0][0] + l[1][0] + l[2][0] + l[3][0] + l.length + "|" + l.indexOf(["a", 1]) + "|" + objs[0].v[0];
            }
            """));
    }

    [Theory]
    [InlineData("l.push([1, \"x\"]);", "Tuple position 1 has type '1', expected 'string'")]
    [InlineData("l.push([\"a\"]);", "Tuple literal arity mismatch: expected 2, got 1")]
    [InlineData("l.unshift([\"a\", 1, 3]);", "Tuple literal arity mismatch: expected 2, got 3")]
    [InlineData("l.splice(0, 0, [\"a\", \"b\"]);", "Tuple position 2 has type ''b'', expected 'number'")]
    [InlineData("l.fill([\"a\", \"b\"]);", "Tuple position 2 has type ''b'', expected 'number'")]
    [InlineData("l.includes([\"a\", \"b\"]);", "Tuple position 2 has type ''b'', expected 'number'")]
    public void WrongLiteralToAnArrayMemberIsRejected(string statement, string message)
    {
        Assert.Contains(Diagnostics($"function f(l: [string, number][]): void {{ {statement} }}"), d => d.Message == message);
    }

    [Fact]
    public void ArrayMembersStillDoNotCheckNonLiteralArguments()
    {
        Assert.Empty(Diagnostics("function f(l: string[], x: any): void { l.push(x); l.push(1 as any); }"));
        Assert.Empty(Diagnostics("function f(l: { a: number }[]): void { const o = { a: 1 }; l.push({ ...o }); }"));
        Assert.Empty(Diagnostics("function f<T>(l: T[], x: T): void { l.push(x); }"));
        Assert.Empty(Diagnostics("function f(l: any[]): void { l.push([1, \"a\"]); l.push({ a: 1 }); }"));
    }

    [Fact]
    public void ConcatKeepsAcceptingAnElementOrAnArrayOfElements()
    {
        Assert.Empty(Diagnostics("function f(l: number[][], m: string[][]): void { l.concat([2]); m.concat([\"b\"]); l.concat([[2]]); }"));
    }

    [Fact]
    public void EnumsAndSizedNumericsInAnArrayMemberContextKeepTheUntypedBinding()
    {
        Assert.Equal("1|1|1|2|2", Run("""
            enum E { A, B }
            export function main(): string {
                const objs: { k: E }[] = [];
                objs.push({ k: E.B });
                const rows: E[][] = [];
                rows.push([E.A]);
                const pairs: [E, number][] = [];
                pairs.push([E.A, 1]);
                const f: float32[][] = [];
                f.push([1, 2]);
                const u: uint8[][] = [];
                u.push([3, 4]);
                return objs.length + "|" + rows.length + "|" + pairs.length + "|" + f[0].length + "|" + u[0].length;
            }
            """));
    }

    [Fact]
    public void AnArrayMemberLiteralWithASpreadKeepsTheUntypedBinding()
    {
        Assert.Equal("3", Run("""
            export function main(): string {
                const l: [number, number, number][] = [];
                const xs = [1, 2];
                l.push([...xs, 3]);
                return String(l[0].length);
            }
            """));
    }

    [Fact]
    public void SatisfiesGivesTupleShapedTargetsToArrayLiterals()
    {
        Assert.Equal("a|b", Run("""
            export function main(): string {
                const t = ["a", 1] satisfies [string, number];
                const r = [["b", 2]] satisfies [string, number][];
                return t[0] + "|" + r[0][0];
            }
            """));
        Assert.NotEmpty(Diagnostics("const t = [1, 2] satisfies [string, number];"));
    }

    [Fact]
    public void AsKeepsTheUntypedOperandBecauseItIsAComparabilityCheck()
    {
        Assert.Empty(Diagnostics("const t = [1, 2] as number[]; const u = { a: 1 } as { a: number; b: string };"));
        Assert.Empty(Diagnostics("const t = [\"a\"] as [string, number?];"));
        Assert.Empty(Diagnostics("function f(x: string | number): void { const t = [x, 1] as [string, number]; }"));
        Assert.Empty(Diagnostics("function f(n: number): void { const t = [n, n] as [int32, int32]; }"));
    }

    [Fact]
    public void ConstructorsWithExplicitTypeArgumentsAndSetEntriesTakeTheElementType()
    {
        Assert.Equal("a|2", Run("""
            class Box<T> { items: T[]; constructor(items: T[]) { this.items = items; } }
            export function main(): string {
                const b = new Box<[string, number]>([["a", 1]]);
                const s = new Set<[string, number]>([["a", 1], ["b", 2]]);
                return b.items[0][0] + "|" + s.size;
            }
            """));
        Assert.Contains(Diagnostics("class Box<T> { constructor(public v: T) {} }\nconst b = new Box<[string, number]>([1, \"a\"]);"),
            d => d.Message.StartsWith("Tuple position 1"));
        Assert.NotEmpty(Diagnostics("const s = new Set<number[]>([[\"a\"]]);"));
    }

    [Fact]
    public void ConstructorsWithoutAnOwnConstructorOrWithARestParameterKeepTheUntypedBinding()
    {
        Assert.NotEmpty(Diagnostics("""
            class Base<T> { constructor(public v: T) {} }
            class Der extends Base<[string, number]> {}
            const d = new Der(["a", 1]);
            """));
        Assert.NotEmpty(Diagnostics("""
            class Many<T> { constructor(...vs: T[]) {} }
            const m = new Many<[string, number]>(["a", 1]);
            """));
    }

    [Fact]
    public void EnumsInASetOrConstructorContextKeepTheUntypedBinding()
    {
        Assert.Equal("1|1", Run("""
            enum E { A, B }
            class Box<T> { items: T[]; constructor(items: T[]) { this.items = items; } }
            export function main(): string {
                const s = new Set<E[]>([[E.A]]);
                const b = new Box<E[]>([[E.B]]);
                return s.size + "|" + b.items.length;
            }
            """));
    }

    private static string Run(string source)
    {
        var parser = new Parser(new Lexer(source).Tokenize());
        var binder = new Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var image = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(image);
        return Assert.IsType<TsStringValue>(new Interpreter().Execute(image, "main")).Value;
    }

    private static IReadOnlyList<Diagnostic> Diagnostics(string source)
    {
        var parser = new Parser(new Lexer(source).Tokenize());
        var binder = new Binder();
        binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        return binder.Diagnostics.All;
    }
}
