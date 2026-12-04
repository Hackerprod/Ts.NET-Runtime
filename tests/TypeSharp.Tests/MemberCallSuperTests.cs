using TypeSharp.Hosting;
using TypeSharp.IR;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.Semantics.Binder;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97: `super.method(...)`. Every expected value is the output of Node.
public sealed class MemberCallSuperTests
{
    public static TheoryData<string, string, string> Calls => new()
    {
        { "chain_and_by_name", """
            class A { m(x: string): string { return "A" + x; } }
            class B extends A { m(x: string): string { return "B" + super.m(x); } r(): string { return super.m("r"); } }
            class C extends B { m(x: string): string { return "C" + super.m(x); } }
            export function run(): string { const a: any = new C(); return new C().m("1") + a.m("2") + new C().r(); }
            """, "CBA1CBA2Ar" },
        { "every_instance_context", """
            class A { v: string = "v"; m(): string { return "A" + this.v; } }
            class B extends A {
              f: string = super.m();
              g: () => string = () => super.m() + "g";
              h: string = "";
              constructor() { super(); this.h = super.m(); const k = () => super.m(); this.h += k(); }
              m(): string { return "B"; }
              get x(): string { return super.m(); }
              set y(s: string) { this.h += s + super.m(); }
              escaped(): () => string { return () => { const inner = () => super.m(); return inner(); }; }
              mapped(): string { return [1, 2].map(i => i + super.m()).join(""); }
              literal(): string { const o = { f: (): string => super.m() }; return o.f(); }
              def(s: string = super.m()): string { return s; }
            }
            export function run(): string { const b = new B(); b.y = "|"; return [b.f, b.g(), b.h, b.x, b.escaped()(), b.mapped(), b.literal(), b.def()].join(","); }
            """, "Av,Avg,AvAv|Av,Av,Av,1Av2Av,Av,Av" },
        { "spread_rest_and_defaults", """
            class A { tag: string = "?"; m(a: string = "d", ...r: string[]): string { return a + ":" + r.join("") + this.tag; } n(x: number, y: number): number { return x + y; } }
            class B extends A { m(a: string = "e", ...r: string[]): string { return "no"; }
              go(): string { this.tag = "T"; const xs: string[] = ["p", "q", "r"]; const ns: number[] = [2, 3];
                return super.m() + super.m(...xs) + super.m("z", ...xs) + super.n(...ns) + super.m(undefined, "u"); } }
            export function run(): string { return new B().go(); }
            """, "d:Tp:qrTz:pqrT5d:uT" },
        { "bracket_parenthesised_and_generic", """
            class A { m(): string { return "A"; } id<T>(x: T): T { return x; } }
            class B extends A { m(): string { return "B"; } go(): string { return super["m"]() + (super.m)() + super.m().toLowerCase() + super.id<string>("g") + super.id("h"); } }
            export function run(): string { return new B().go(); }
            """, "AAagh" },
        { "async_methods", """
            class A { async m(n: number): Promise<string> { await Promise.resolve(1); return "A" + n; } }
            class B extends A { async m(n: number): Promise<string> { const x = await super.m(n); const f = async () => await super.m(n + 1); return "B" + x + await f(); } }
            export async function run(): Promise<string> { return await new B().m(1); }
            """, "BA1A2" },
        { "recursion_through_super", """
            class A { m(n: number): number { return n <= 0 ? 0 : this.k(n); } k(n: number): number { return 1 + this.m(n - 1); } }
            class B extends A { m(n: number): number { return super.m(n); } }
            export function run(): string { let r = "" + new B().m(500); try { new B().m(400000); } catch (e: any) { r += e instanceof RangeError; } return r; }
            """, "500true" },
        { "never_a_static_method", """
            class A { m(): string { return "A"; } }
            class B extends A { static m(): string { return "S"; } }
            class C extends B { go(): string { return super.m(); } }
            export function run(): string { return new C().go() + B.m(); }
            """, "AS" },
        { "non_null_asserted_callee", """
            class A { constructor() {} m(a: string = "d"): string { return a; } id<T>(x: T): T { return x; } }
            class B extends A {
              f: string = super.m!("f");
              r: string = "";
              constructor() { super(); this.r = super.m!("k") + super["m"]!("b") + (super.m!)("p") + (super.m)!("q"); }
              m(a: string = "e"): string { return "B"; }
              go(): string { const k = () => super.m!("a"); const xs: string[] = ["s"];
                return super.m!() + super.m!!("2") + super.id!<string>("g") + super.m!(...xs) + k() + super.m!("L").toLowerCase(); }
            }
            export function run(): string { const b = new B(); return b.f + "," + b.r + "," + b.go(); }
            """, "f,kbpq,d2gsal" },
        { "own_field_is_ignored", """
            class A { m(): string { return "A"; } }
            class B extends A { go(): string { const s: any = this; s.m = () => "F"; return super.m(); } }
            export function run(): string { return new B().go(); }
            """, "A" },
        { "constructor_keeps_the_base_method", """
            class A { x: string = ""; m(): string { return "A"; } }
            class B extends A { constructor() { super(); this.x = super.m(); } m(): string { return "B"; } }
            class C extends B { m(): string { return "C"; } }
            export function run(): string { return new C().x; }
            """, "A" },
        { "classes_called_value_and_spread", """
            class value { static s(): string { return "s"; } m(): string { return "v"; } }
            class spread extends value { static s2(): string { return "2"; } m(): string { return "p" + super.m(); } }
            export function run(): string { return new spread().m() + value.s() + spread.s2(); }
            """, "pvs2" },
        { "error_toString_in_a_direct_subclass", """
            class AppError extends Error { toString(): string { return "A<" + super.toString() + ">"; } }
            class R extends RangeError { toString(): string { return super.toString(); } }
            export function run(): string { return new AppError("x").toString() + new R("rr").toString() + new R().toString(); }
            """, "A<Error: x>RangeError: rrRangeError" },
        { "error_toString_through_the_chain", """
            class AppError extends Error { describe(): string { return "d:" + this.message; } toString(): string { return "A<" + super.toString() + ">"; } }
            class Mid extends AppError {}
            class NotFound extends Mid { constructor(m: string) { super(m); this.name = "NF"; } toString(): string { return "N<" + super.toString() + ">"; } describe(): string { return "n" + super.describe(); } }
            class Plain extends Error {}
            class Below extends Plain { go(): string { return super.toString(); } }
            export function run(): string { return new NotFound("y").toString() + new NotFound("y").describe() + new Below("b").go(); }
            """, "N<A<NF: y>>nd:yError: b" },
        { "user_class_called_Error", """
            class Error { message: string = "u"; toString(): string { return "user" + this.message; } }
            class S extends Error { toString(): string { return "S" + super.toString(); } }
            export function run(): string { return new S().toString(); }
            """, "Suseru" },
        { "builtin_name_taken_elsewhere", """
            class P extends RangeError { toString(): string { return "P " + super.toString(); } }
            class Q extends P { toString(): string { return "Q " + super.toString(); } }
            function g(): string { class RangeError { toString(): string { return "user"; } } return new RangeError().toString(); }
            export function run(): string { return new Q("x").toString() + g(); }
            """, "Q P RangeError: xuser" },
        { "below_a_generic_base", """
            class G<T> { m(): string { return "G"; } }
            class S extends G<number> { n(): string { return "n"; } }
            class T extends S { go(): string { return super.n(); } }
            export function run(): string { return new T().go(); }
            """, "n" },
        { "homonym_subclasses_of_one_base", """
            class P { m(): string { return "P"; } }
            function g(): string { class S extends P { go(): string { return super.m(); } } return new S().go(); }
            function h(): string { class S {} return "x"; }
            export function run(): string { return g() + h(); }
            """, "Px" },
        { "homonym_that_does_not_emit_the_method", """
            class P { m(): string { return "P"; } }
            class Q extends P {}
            class D extends Q { m(): string { return "D" + super.m(); } }
            function h(): string { class Z { n(): string { return "n"; } } return new Z().n(); }
            export function run(): string { return new D().m() + h(); }
            """, "DPn" },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task FromSource(string name, string source, string expected)
    {
        _ = name;
        Assert.Equal(expected, await RunAsync(("app.ts", source)));
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task FromASerializedImage(string name, string source, string expected)
    {
        // The probe of an async entry point returns a promise.
        if (name == "async_methods")
            return;
        await using var runtime = await BuildAsync(("app.ts", source));
        Assert.Equal(expected, Run(RoundTrip(runtime.ActiveGeneration!.Modules["app"].Bytecode)));
    }

    private const string Prelude = """
        class A { f: string = "f"; fn: () => string = () => "f"; m(): string { return "A"; } t(x: any): string { return "t"; } static s(): string { return "s"; } get x(): string { return "x"; } get xf(): () => string { return () => "x"; } #p(): string { return "p"; } }
        abstract class Q { abstract z(): string; o?(): string; o2(): string { return ""; } }
        class G<T> { g(): string { return "g"; } }
        class N { m(): string { return "N"; } }
        """;

    // Each is an error of Node or of the TypeScript compiler, or a documented limit.
    public static TheoryData<string, string, string> Rejected => new()
    {
        { "nested_function", """
            class B extends A { go(): string { function f(): string { return super.m(); } return f(); } }
            """, "instance method, accessor" },
        { "function_expression", """
            class B extends A { go(): string { const f = function (): string { return super.m(); }; return f(); } }
            """, "instance method, accessor" },
        { "object_literal_method", """
            class B extends A { go(): string { const o = { f(): string { return super.m(); } }; return o.f(); } }
            """, "instance method, accessor" },
        { "nested_class_without_a_base", """
            class B extends A { go(): string { class In { f(): string { return super.m(); } } return new In().f(); } }
            """, "instance method, accessor" },
        { "static_method", """
            class B extends A { static go(): string { return super.m(); } }
            """, "instance method, accessor" },
        { "static_method_calling_a_static", """
            class B extends A { static go(): string { return super.s(); } }
            """, "instance method, accessor" },
        { "static_accessor", """
            class B extends A { static get z(): string { return super.m(); } }
            """, "instance method, accessor" },
        { "static_field", """
            class B extends A { static z: string = super.m(); }
            """, "instance method, accessor" },
        { "static_block", """
            class B extends A { static z: string; static { B.z = super.m(); } }
            """, "instance method, accessor" },
        { "constructor_parameter_default", """
            class B extends A { constructor(x: string = super.m()) { super(); } }
            """, "instance method, accessor" },
        { "class_without_a_base", """
            class B { go(): string { return super.m(); } }
            """, "instance method, accessor" },
        { "top_level", """
            const z: string = super.m();
            """, "instance method, accessor" },
        { "static_method_from_an_instance", """
            class B extends A { go(): string { return super.s(); } }
            """, "No member 's'" },
        { "missing_member", """
            class B extends A { go(): string { return super.nothing(); } }
            """, "No member 'nothing'" },
        { "field_read", """
            class B extends A { go(): string { return super.f; } }
            """, "only be used as" },
        { "field_call", """
            class B extends A { go(): string { return super.fn(); } }
            """, "'fn' is a field of 'A'" },
        { "accessor_read", """
            class B extends A { go(): string { return super.x; } }
            """, "only be used as" },
        { "accessor_call", """
            class B extends A { go(): string { return super.xf(); } }
            """, "'xf' is an accessor of 'A'" },
        { "cast_callee", """
            class B extends A { go(): string { return (super.m as any)(); } }
            """, "cannot wrap a 'super' method" },
        { "cast_callee_in_a_constructor", """
            class B extends A { constructor() { super(); (super["m"] as () => string)(); } }
            """, "cannot wrap a 'super' method" },
        { "satisfies_callee", """
            class B extends A { go(): string { return ((super.m satisfies unknown)!)(); } }
            """, "cannot wrap a 'super' method" },
        { "asserted_super", """
            class B extends A { go(): string { return super!.m(); } }
            """, "only be used as" },
        { "asserted_method_value", """
            class B extends A { go(): void { const f = super.m!; } }
            """, "only be used as" },
        { "asserted_optional_call", """
            class B extends A { go(): void { super.m!?.(); } }
            """, "only be used as" },
        { "bare", """
            class B extends A { go(): void { const s = super; } }
            """, "only be used as" },
        { "bare_in_a_constructor", """
            class B extends A { constructor() { super(); const s = super; } }
            """, "only be used as" },
        { "super_call_in_a_method", """
            class B extends A { go(): void { super(); } }
            """, "derived class constructor" },
        { "parenthesised_super_call", """
            class B extends A { constructor() { (super)(); } }
            """, "only be used as" },
        { "optional_super_call", """
            class B extends A { constructor() { super?.(); } }
            """, "only be used as" },
        { "assignment", """
            class B extends A { go(): void { super.m = (): string => "z"; } }
            """, "only be used as" },
        { "compound_assignment", """
            class B extends A { go(): void { super.f += "1"; } }
            """, "only be used as" },
        { "delete", """
            class B extends A { go(): void { delete super.f; } }
            """, "only be used as" },
        { "destructuring_target", """
            class B extends A { go(): void { [super.f] = ["2"]; } }
            """, "only be used as" },
        { "method_as_a_value", """
            class B extends A { go(): string { const f = super.m; return f(); } }
            """, "only be used as" },
        { "method_as_an_argument", """
            class B extends A { go(): string { return [1].map(super.m).join(); } }
            """, "only be used as" },
        { "element_as_a_value", """
            class B extends A { go(): void { const f = super["m"]; } }
            """, "only be used as" },
        { "computed_call", """
            class B extends A { go(k: string): void { super[k](); } }
            """, "only be used as" },
        { "tagged_template", """
            class B extends A { go(): string { return super.t`x`; } }
            """, "only be used as" },
        { "optional_call", """
            class B extends A { go(): void { super.m?.(); } }
            """, "only be used as" },
        { "optional_member", """
            class B extends A { go(): void { super?.m(); } }
            """, "only be used as" },
        { "parenthesised_super", """
            class B extends A { go(): void { (super).m(); } }
            """, "only be used as" },
        { "private_name", """
            class B extends A { go(): string { return super.#p(); } }
            """, "only be used as" },
        { "abstract_method", """
            class B extends Q { z(): string { return super.z(); } }
            """, "TS2513" },
        { "method_without_a_body", """
            class B extends Q { go(): string { return super.o(); } }
            """, "needs a method with a body" },
        { "wrong_arity", """
            class B extends A { go(): string { return super.t(); } }
            """, "Expected 1 argument" },
        { "generic_base", """
            class B extends G<number> { go(): string { return super.g(); } }
            """, "needs a base class the compiler can name" },
        { "method_of_a_generic_base_further_up", """
            class S extends G<number> {} class B extends S { go(): string { return super.g(); } }
            """, "No member 'g'" },
        { "class_expression_base", """
            const K = class Named { k(): string { return "k"; } }; class B extends K { go(): string { return super.k(); } }
            """, "No member 'k'" },
        { "toString_without_a_declaration", """
            class B extends A { go(): string { return super.toString(); } }
            """, "No member 'toString'" },
        { "local_base_declared_twice", """
            function g(): void { class L { m(): string { return "g"; } } class D extends L { go(): string { return super.m(); } } } function h(): void { class L { m(): string { return "h"; } } }
            """, "class 'L' is declared more than once" },
        { "local_base_merged_with_a_homonym", """
            function h(): void { class L { m(): string { return "h"; } } } function g(): void { class L extends N {} class D extends L { go(): string { return super.m(); } } }
            """, "class 'L' is declared more than once" },
        { "homonym_subclasses_of_two_bases", """
            function g(): void { class S extends N {} } function h(): void { class S extends Q { go(): string { return super.o2(); } z(): string { return ""; } } }
            """, "extend different classes" },
        { "homonym_without_extends", """
            function g(): void { class S extends N {} } function h(): void { class S { go(): string { return super.m(); } } }
            """, "instance method, accessor" },
    };

    [Theory]
    [MemberData(nameof(Rejected))]
    public async Task IsACompileError(string name, string source, string message)
    {
        _ = name;
        var error = await BuildErrorAsync(("app.ts", Prelude + "\n" + source + "\nexport function run(): string { return \"\"; }"));
        Assert.NotNull(error);
        Assert.Contains(message, error);
        Assert.DoesNotContain("TS4001", error);
    }

    // Two modules whose classes call each other's methods through `super`, with Error below one.
    [Fact]
    public async Task AcrossModules()
    {
        const string shapes = "export class A { m(): string { return \"A\"; } } export class E extends Error {}";
        const string middle = "import { A, E } from \"./shapes\"; export class B extends A {} export class F extends E {}";
        const string app = """
            import { B, F } from "./middle";
            class C extends B { m(): string { return "C" + super.m(); } }
            class G extends F { toString(): string { return "G " + super.toString(); } }
            export function run(): string { return new C().m() + new G("q").toString(); }
            """;
        Assert.Equal("CAG Error: q", await RunAsync(("shapes.ts", shapes), ("middle.ts", middle), ("app.ts", app)));
    }

    // Another module declares an empty class with the name of the base: the declaring class is named.
    [Fact]
    public async Task ABaseNameRepeatedAcrossModules()
    {
        const string library = """
            class P { m(): string { return "P"; } }
            class C extends P {}
            class D extends C { m(): string { return "D" + super.m(); } }
            export function make(): string { return new D().m(); }
            """;
        const string app = "import { make } from \"./library\"; class C {} export function run(): string { new C(); return make(); }";
        Assert.Equal("DP", await RunAsync(("library.ts", library), ("app.ts", app)));
    }

    // Two modules with a class of one name that both declare the method cannot be told apart.
    [Fact]
    public async Task ADeclaringNameRepeatedAcrossModules()
    {
        const string other = "export function make(): string { return \"\"; } class A { m(): string { return \"other\"; } }";
        const string app = "class A { m(): string { return \"A\"; } } class B extends A { go(): string { return super.m(); } } export function run(): string { return new B().go(); }";
        var error = await BuildErrorAsync(("other.ts", other), ("app.ts", app));
        Assert.Contains("several classes named 'A' declare 'm'", error);
    }

    // A module compiled alone has no compilation to report the ambiguity; its IR generation fails.
    [Fact]
    public void AModuleCompiledAloneRejectsAnAmbiguousSuperCall()
    {
        const string source = "function g(): void { class L { m(): void {} } class D extends L { go(): void { super.m(); } } } function h(): void { class L {} }";
        var parser = new Parser(new Lexer(source, "app.ts").Tokenize());
        var binder = new Binder();
        var bound = binder.Bind(parser.Parse("app.ts"));
        Assert.False(binder.Diagnostics.HasErrors);
        var error = Assert.Throws<InvalidOperationException>(() => new IRGenerator().Generate(bound));
        Assert.Contains("class 'L' is declared more than once", error.Message);
    }

    private const string Library = """
        export class A { m(): string { return "A"; } }
        export class B extends A {}
        """;

    private const string User = """
        import { B } from "./base";
        class C extends B { m(): string { return "C" + super.m(); } }
        export function run(): string { try { return new C().m(); } catch (e: any) { return (e instanceof TypeError) + ":" + e.message; } }
        """;

    // Images compiled separately: an ancestor without the class tables is followed through the lineage.
    [Theory]
    [InlineData(true, "CA")]
    [InlineData(false, "true:super.m is not a function")]
    public async Task AnAncestorOfAnImageWithoutTheTables(bool lineage, string expected)
    {
        await using var runtime = await BuildAsync(("base.ts", Library), ("app.ts", User));
        var modules = runtime.ActiveGeneration!.Modules;
        var old = WithoutClassTables(modules["base"].Bytecode, lineage);
        Assert.Equal(expected, Run(Link(new TsModule("base", "base.ts", old, 1), modules["app"])));
    }

    // A static of a table-less ancestor is passed over.
    [Fact]
    public async Task AStaticOfAnImageWithoutTheTablesIsPassedOver()
    {
        await using var runtime = await BuildAsync(
            ("base.ts", "export class A { m(): string { return \"A\"; } } export class B extends A { static m(): string { return \"S\"; } }"),
            ("app.ts", User));
        var modules = runtime.ActiveGeneration!.Modules;
        var old = WithoutClassTables(modules["base"].Bytecode, lineage: true);
        Assert.Equal("CA", Run(Link(new TsModule("base", "base.ts", old, 1), modules["app"])));
    }

    // A second image repeats a name: nothing is guessed from the written base up to the declaring
    // class, even when the written base declares the method.
    [Theory]
    [InlineData(false, "B", "true:super.m is not a function")]
    [InlineData(false, "A", "true:super.m is not a function")]
    [InlineData(true, "B", "true:super.m is not a function")]
    [InlineData(true, "A", "CB")]
    public async Task AnImageThatRepeatsAName(bool baseDeclares, string repeated, string expected)
    {
        var library = baseDeclares
            ? Library.Replace("extends A {}", "extends A { m(): string { return \"B\"; } }") : Library;
        await using var runtime = await BuildAsync(("base.ts", library), ("app.ts", User));
        await using var other = await BuildAsync(("extra.ts", $"export class {repeated} {{}}"));
        var modules = runtime.ActiveGeneration!.Modules;
        var linked = Link(modules["base"], modules["app"], other.ActiveGeneration!.Modules["extra"]);
        Assert.Equal(expected, Run(linked));
    }

    // The reserved operands are targets of CALL only.
    [Theory]
    [InlineData(Opcodes.CallVirt)]
    [InlineData(Opcodes.CallHost)]
    [InlineData(Opcodes.NewObject)]
    [InlineData(Opcodes.MakeClosure)]
    public async Task TheVerifierRejectsASuperOperandElsewhere(byte opcode)
    {
        await using var runtime = await BuildAsync(("app.ts",
            "class A { m(): void {} } class B extends A { m(): void { super.m(); } } export function run(): string { return \"\"; }"));
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        var function = image.Functions[image.FunctionIndex["B::m"]];
        int at = 0;
        while (function.Instructions[at] != Opcodes.Call)
            at += OpcodeFormats.InstructionSize(function.Instructions[at]);
        BytecodeVerifier.Verify(image);
        function.Instructions[at] = opcode;
        Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(image));
    }

    // Each row: the files before, the file the reload writes, and what run() answers before and after.
    public static TheoryData<string, string, string, string, string, string> Reloads => new()
    {
        { "an_intermediate_class_gains_and_overrides",
            "export class A { m(): string { return \"A\"; } } export class B extends A {}",
            "import { B } from \"./base\"; class C extends B { m(): string { return \"C\" + super.m(); } } export function run(): string { return new C().m(); }",
            "base", "export class A { m(): string { return \"A\"; } } export class B extends A { m(): string { return \"B\"; } }", "CA>CB" },
        { "an_intermediate_class_drops_the_override",
            "export class A { m(): string { return \"A\"; } } export class B extends A { m(): string { return \"B\"; } }",
            "import { B } from \"./base\"; class C extends B { m(): string { return \"C\" + super.m(); } } export function run(): string { return new C().m(); }",
            "base", "export class A { m(): string { return \"A2\"; } } export class B extends A {}", "CB>CA2" },
        { "the_subclass_changes",
            "export class A { m(): string { return \"A\"; } n(): string { return \"N\"; } }",
            "import { A } from \"./base\"; class C extends A { m(): string { return \"C\"; } } export function run(): string { return new C().m(); }",
            "app", "import { A } from \"./base\"; class C extends A { m(): string { return \"C\" + super.m() + super.n(); } } export function run(): string { return new C().m(); }", "C>CAN" },
        { "the_base_changes_to_another_class",
            "export class A { m(): string { return \"A\"; } } export class Z { m(): string { return \"Z\"; } } export class B extends A {}",
            "import { B } from \"./base\"; class C extends B { go(): string { return super.m(); } } export function run(): string { return new C().go(); }",
            "base", "export class A { m(): string { return \"A\"; } } export class Z { m(): string { return \"Z\"; } } export class B extends Z {}", "A>Z" },
        { "below_a_repeated_name",
            "export class A { m(): string { return \"A\"; } } export class B extends A {}",
            "import { B } from \"./base\"; class C extends B { go(): string { return super.m(); } } function h(): void { class A {} } export function run(): string { return new C().go(); }",
            "base", "export class A { m(): string { return \"A\"; } } export class B extends A { m(): string { return \"B\"; } }", "A>B" },
    };

    [Theory]
    [MemberData(nameof(Reloads))]
    public async Task Reloading(string name, string baseSource, string appSource, string changed, string text, string expected)
    {
        _ = name;
        var directory = Directory.CreateTempSubdirectory("ts-rt97-");
        try
        {
            void Write(string file, string source) => File.WriteAllText(Path.Combine(directory.FullName, file + ".ts"), source);
            Write("base", baseSource);
            Write("app", appSource);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            var errors = new List<string>();
            runtime.ReloadError += (_, e) => errors.Add(e.ModuleName);
            var before = await runtime.InvokeAsync<string>("app", "run");
            Write(changed, text);
            Assert.True(await runtime.ReloadAsync(Path.Combine(directory.FullName, changed + ".ts")));
            Assert.Equal(expected, before + ">" + await runtime.InvokeAsync<string>("app", "run"));
            Assert.Empty(errors);
        }
        finally { directory.Delete(recursive: true); }
    }

    // A base that stops offering the method fails the compilation of the reload.
    [Theory]
    [InlineData("export class A {} export class B extends A {}")]
    [InlineData("export class A { m(): string { return \"A\"; } } export class B extends A { get m(): string { return \"B\"; } }")]
    public async Task ReloadingABaseWithoutTheMethodFails(string changed)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt97-");
        try
        {
            var path = Path.Combine(directory.FullName, "base.ts");
            File.WriteAllText(path, Library);
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"), User);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            File.WriteAllText(path, changed);
            Assert.False(await runtime.ReloadAsync(path));
            Assert.Equal("CA", await runtime.InvokeAsync<string>("app", "run"));
        }
        finally { directory.Delete(recursive: true); }
    }

    private const string PendingBase = "export class A { m(): string { return \"A\"; } }";
    private const string PendingMid = "import { A } from \"./base\"; export class B extends A {}";
    private const string PendingMidWithM = "import { A } from \"./base\"; export class B extends A { m(): string { return \"B\"; } }";
    private const string PendingOther = "export function h(): string { return \"h\"; }";
    private const string RepeatsA = "export function h(): string { class A {} return \"h\"; }";
    private const string RepeatsB = "export function h(): string { class B {} return \"h\"; }";

    private static string PendingApp(string body, string extra = "") => $$"""
        import { h } from "./other";
        import { B } from "./mid";
        class C extends B { go(): string { {{body}} } m(): string { return "C"; } toString(): string { return "Cts"; } }
        {{extra}}
        export function run(): string { try { return new C().go(); } catch (e: any) { return e.message; } }
        """;

    private const string CallsM = "return super.m();";

    // The pending module's `super` is bound to one function, and the reload moves the method.
    [Theory]
    [InlineData(CallsM)]
    [InlineData("return \"x\" + super.m();")]
    [InlineData("return \"gone\";")]
    public async Task ReloadingMovesTheMethodOfAPendingSuperCall(string pendingBody)
    {
        await using var session = await PendingSession.StartAsync(PendingMid, RepeatsA, PendingApp(CallsM));
        Assert.Equal("A", await session.RunAsync());
        session.Write("app", PendingApp(pendingBody) + "// edited");

        await session.ReloadReporting("mid", PendingMidWithM, "app");
        await session.ReloadReporting("other", RepeatsA + "// again", "app");
        await session.ReloadReporting("app", PendingApp(CallsM) + "// reloaded");
        Assert.Equal("B", await session.RunAsync());
    }

    [Fact]
    public async Task ReloadingGivesAPendingSuperToStringAFunction()
    {
        const string errors = "export class A extends Error {}";
        const string repeats = "export function h(): string { class Error {} return \"h\"; }";
        var app = PendingApp("return super.toString();");
        await using var session = await PendingSession.StartAsync(PendingMid, repeats, app, errors);
        Assert.Equal("Error", await session.RunAsync());
        session.Write("app", app + "// edited");

        await session.ReloadReporting("mid",
            "import { A } from \"./base\"; export class B extends A { toString(): string { return \"Bts\"; } }", "app");
        await session.ReloadReporting("app", app + "// reloaded");
        Assert.Equal("Bts", await session.RunAsync());
    }

    // A class name becomes repeated, or unique again, while the module with the `super` is pending.
    [Theory]
    [InlineData(PendingMid, PendingOther, RepeatsB, "A", "super.m is not a function", "A")]
    [InlineData(PendingMidWithM, PendingOther, RepeatsB, "B", "super.m is not a function", "B")]
    [InlineData(PendingMid, PendingOther, RepeatsA, "A", "super.m is not a function", "A")]
    [InlineData(PendingMid, RepeatsA, PendingOther, "A", "A", "A")]
    public async Task ReloadingRepeatsANameBelowAPendingSuperCall(string mid, string other, string changed,
        string before, string pending, string after)
    {
        var app = PendingApp(CallsM);
        await using var session = await PendingSession.StartAsync(mid, other, app);
        Assert.Equal(before, await session.RunAsync());
        session.Write("app", app + "// edited");

        await session.ReloadReporting("other", changed, "app");
        Assert.Equal(pending, await session.RunAsync());
        await session.ReloadReporting("app", app + "// reloaded");
        Assert.Equal(after, await session.RunAsync());
    }

    // The module with the `super` is compiled again while the base it names has pending changes.
    [Theory]
    [InlineData("app", PendingMid, PendingMidWithM, "super.m is not a function", "B")]
    [InlineData("app", PendingMidWithM, PendingMid, "A", "A")]
    [InlineData("base", PendingMid, PendingMidWithM, "super.m is not a function", "B")]
    [InlineData("base", PendingMidWithM, PendingMid, "A", "A")]
    public async Task ReloadingCompilesASuperCallAgainstAPendingBase(string reloaded, string mid, string pendingMid,
        string pending, string after)
    {
        var app = PendingApp(CallsM);
        await using var session = await PendingSession.StartAsync(mid, RepeatsA, app);
        session.Write("mid", pendingMid);

        await session.ReloadReporting(reloaded, (reloaded == "app" ? app : PendingBase) + "// edited", "app");
        Assert.Equal(pending, await session.RunAsync());
        await session.ReloadReporting("mid", pendingMid);
        Assert.Equal(after, await session.RunAsync());
    }

    // Undoing the pending edit is no reload: the reported module is replaced by the next one.
    [Fact]
    public async Task UndoingAPendingEditWaitsForTheNextReload()
    {
        var app = PendingApp(CallsM);
        await using var session = await PendingSession.StartAsync(PendingMidWithM, RepeatsA, app);
        session.Write("mid", PendingMid);
        await session.ReloadReporting("app", app + "// edited", "app");
        session.Write("mid", PendingMidWithM);
        Assert.Equal("A", await session.RunAsync());

        await session.ReloadReporting("other", RepeatsA + "// edited");
        Assert.Equal("B", await session.RunAsync());
    }

    // A pending edit that leaves every running `super` call right is not reported.
    [Theory]
    [InlineData(PendingOther, "mid", PendingMidWithM, CallsM, "B")]
    [InlineData(RepeatsA, "base", PendingBase + "// edited", CallsM, "A")]
    [InlineData(RepeatsA, "mid", PendingMid + "// edited", CallsM, "A")]
    [InlineData(PendingOther, "mid", PendingMidWithM, "return \"none\";", "none")]
    public async Task ReloadingKeepsAPendingSuperCallThatStaysRight(string other, string reloaded, string text,
        string body, string expected)
    {
        var app = PendingApp(body, "class D extends A0 { go(): string { return super.n(); } }")
            .Replace("import { B }", "import { A0 } from \"./zero\";\nimport { B }");
        await using var session = await PendingSession.StartAsync(PendingMid, other, app,
            PendingBase, ("zero", "export class A0 { n(): string { return \"n\"; } }"));
        session.Write("app", PendingApp("return super.m() + \"new\";") + "// edited");

        await session.ReloadReporting(reloaded, text);
        Assert.Equal(expected, await session.RunAsync());
    }

    // The running sources of the pending module no longer compile against the others.
    [Fact]
    public async Task ReloadingReportsSuperCallsItCannotMatch()
    {
        const string other = "export function h(): string { return \"h\"; } export function gone(): void {}";
        var app = PendingApp(CallsM).Replace("{ h }", "{ h, gone }");
        await using var session = await PendingSession.StartAsync(PendingMid, other, app);
        session.Write("app", PendingApp(CallsM));

        await session.ReloadReporting("other", PendingOther, "app");
        await session.ReloadReporting("app", PendingApp(CallsM) + "// edited");
    }

    private sealed class PendingSession(DirectoryInfo directory, TypeSharpRuntime runtime) : IAsyncDisposable
    {
        private readonly List<string> _errors = new();

        internal static async Task<PendingSession> StartAsync(string mid, string other, string app,
            string baseSource = PendingBase, params (string Name, string Source)[] more)
        {
            var directory = Directory.CreateTempSubdirectory("ts-rt97-");
            foreach (var (name, source) in more.Concat([("base", baseSource), ("mid", mid), ("other", other), ("app", app)]))
                File.WriteAllText(Path.Combine(directory.FullName, name + ".ts"), source);
            var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            var session = new PendingSession(directory, runtime);
            runtime.ReloadError += (_, e) => session._errors.Add(e.ModuleName);
            return session;
        }

        internal void Write(string name, string source) =>
            File.WriteAllText(Path.Combine(directory.FullName, name + ".ts"), source);

        internal Task<string> RunAsync() => runtime.InvokeAsync<string>("app", "run");

        internal async Task ReloadReporting(string name, string source, params string[] reported)
        {
            _errors.Clear();
            Write(name, source);
            Assert.True(await runtime.ReloadAsync(Path.Combine(directory.FullName, name + ".ts")),
                string.Join(",", _errors));
            Assert.Equal(reported, _errors);
        }

        public async ValueTask DisposeAsync()
        {
            await runtime.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }

    private static BytecodeModule Link(params TsModule[] modules)
    {
        var names = new HashSet<string>();
        return TypeSharpRuntime.CreateLinkedModule(
            new RuntimeGeneration(1, modules.ToDictionary(module => module.Name)), names, names);
    }

    // The image as a compiler without the class tables wrote it: no table and no instance marks.
    private static BytecodeModule WithoutClassTables(BytecodeModule image, bool lineage) => new(image.Name, image.Functions
        .Where(f => !f.Name.Contains("TSNET.RT97/", StringComparison.Ordinal))
        .Select(f => new BytecodeFunction(f.Name, f.Instructions, f.ParameterCount, f.LocalCount, f.IsAsync,
            f.StringConstants.Where(s => s != "\u0001TSNET.RT97/method").ToArray(),
            f.IntegerConstants, f.DoubleConstants, f.DecimalConstants, f.OperandStackCapacity)).ToArray())
    { ClassLineage = lineage ? image.ClassLineage : null };

    private static BytecodeModule RoundTrip(BytecodeModule image)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, image);
        stream.Position = 0;
        return BytecodeSerializer.Deserialize(stream);
    }

    private static string? Run(BytecodeModule image)
    {
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        foreach (var name in image.FunctionIndex.Keys.Where(n => n.StartsWith("$module_init_", StringComparison.Ordinal)))
            vm.Execute(image, name, context: context);
        var entry = image.FunctionIndex.Keys.First(n => n == "run" || n.StartsWith("$module_app_", StringComparison.Ordinal) && n.EndsWith("_run", StringComparison.Ordinal));
        return vm.Execute(image, entry, context: context)?.ToString();
    }
}
