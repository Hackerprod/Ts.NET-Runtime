using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.Semantics.Symbols;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-87: class accessors reached by name. Every expected value is the output of Node for the same source.
public sealed class ClassAccessorDispatchTests
{
    public static TheoryData<string, string, string> Routes => new()
    {
        { "interface", """
            class C { n: number = 1; log: string = ""; get x(): number { this.log += "g;"; return this.n; } set x(v: number) { this.log += "s" + v + ";"; this.n = v; } }
            interface I { x: number; log: string }
            function f(i: I): string { i.x = 4; return "" + i.x; }
            export function run(): string { const o = new C(); return f(o) + " " + o.log; }
            """, "4 s4;g;" },
        { "any", """
            class C { n: number = 1; log: string = ""; get x(): number { this.log += "g;"; return this.n; } set x(v: number) { this.log += "s" + v + ";"; this.n = v; } }
            export function run(): string { const a: any = new C(); a.x = 4; return a.x + " " + a.log; }
            """, "4 s4;g;" },
        { "union", """
            class C { n: number = 1; log: string = ""; get x(): number { this.log += "g;"; return this.n; } set x(v: number) { this.log += "s" + v + ";"; this.n = v; } }
            class D { get x(): number { return 9; } }
            function f(u: C | D): number { return u.x; }
            export function run(): string { return f(new C()) + " " + f(new D()); }
            """, "1 9" },
        { "generic_constraint", """
            class C { n: number = 1; log: string = ""; get x(): number { this.log += "g;"; return this.n; } set x(v: number) { this.log += "s" + v + ";"; this.n = v; } }
            interface I { x: number }
            function f<T extends I>(t: T): number { t.x = 3; return t.x; }
            function g<T extends C>(t: T): number { t.x = 5; return t.x; }
            export function run(): string { return f(new C()) + " " + g(new C()); }
            """, "3 5" },
        { "element", """
            class C { n: number = 1; log: string = ""; get x(): number { this.log += "g;"; return this.n; } set x(v: number) { this.log += "s" + v + ";"; this.n = v; } }
            export function run(): string { const a: any = new C(); const k: string = "x"; a["x"] = 2; const p = a["x"]; a[k] = 6; return p + " " + a[k] + " " + a.log; }
            """, "2 6 s2;g;s6;g;" },
        { "optional", """
            class C { n: number = 1; log: string = ""; get x(): number { this.log += "g;"; return this.n; } set x(v: number) { this.log += "s" + v + ";"; this.n = v; } }
            export function run(): string { const a: any = new C(); const none: any = undefined; return a?.x + " " + a?.["x"] + " " + none?.x + " " + a.log; }
            """, "1 1 undefined g;g;" },
        { "compound", """
            class C { n: number = 1; log: string = ""; get x(): number { this.log += "g;"; return this.n; } set x(v: number) { this.log += "s" + v + ";"; this.n = v; } }
            export function run(): string { const a: any = new C(); const k: string = "x"; a.x += 2; a.x++; --a.x; a[k] += 10; a[k]--; const post = a.x++; const pre = ++a[k]; return post + " " + pre + " " + a.n + " " + a.log; }
            """, "12 14 14 g;s3;g;s4;g;s3;g;s13;g;s12;g;s13;g;s14;" },
        { "destructure", """
            class C { n: number = 1; log: string = ""; get x(): number { this.log += "g;"; return this.n; } set x(v: number) { this.log += "s" + v + ";"; this.n = v; } }
            function p({ x }: any): number { return x; }
            export function run(): string { const a: any = new C(); const { x } = a; const { x: y, ...rest } = a; let z: any = 0; ({ x: z } = a); ({ x: a.x } = { x: 8 }); return x + " " + y + " " + z + " " + p(a) + " " + JSON.stringify(Object.keys(rest)) + " " + a.log; }
            """, "1 1 1 8 [\"n\",\"log\"] g;g;g;s8;g;" },
        { "keys_and_spread", """
            class C { n: number = 1; log: string = ""; get x(): number { this.log += "g;"; return this.n; } set x(v: number) { this.log += "s" + v + ";"; this.n = v; } }
            export function run(): string { const a: any = new C(); const s: any = { ...a }; return JSON.stringify(Object.keys(a)) + JSON.stringify(a) + JSON.stringify(s) + ("x" in a) + Object.hasOwn(a, "x") + a.log; }
            """, "[\"n\",\"log\"]{\"n\":1,\"log\":\"\"}{\"n\":1,\"log\":\"\"}truefalse" },
        { "inherited", """
            class C { n: number = 1; log: string = ""; get x(): number { this.log += "g;"; return this.n; } set x(v: number) { this.log += "s" + v + ";"; this.n = v; } }
            class D extends C {} class E extends D {}
            export function run(): string { const a: any = new E(); a.x = 2; return "" + a.x + " " + String("x" in a) + " " + a.log; }
            """, "2 true s2;g;" },
        { "override_any", """
            class B { get x(): string { return "B"; } set x(v: string) { } }
            class D extends B { get x(): string { return "D"; } }
            export function run(): string { const a: any = new D(); let r: string = a.x; try { a.x = "q"; } catch (e: any) { r += " " + (e instanceof TypeError) + " " + e.message; } return r; }
            """, "D true Cannot set property x of #<D> which has only a getter" },
        { "setter_only", """
            class C { n: number = 0; set x(v: number) { this.n = v; } }
            export function run(): string { const a: any = new C(); a.x = 5; return String(a.x) + " " + a.n + " " + String(a["x"]); }
            """, "undefined 5 undefined" },
        { "getter_only", """
            class C { get x(): number { return 1; } }
            interface I { x: number }
            function w(i: I): string { try { i.x = 2; } catch (e: any) { return e.message; } return "no"; }
            export function run(): string { const a: any = new C(); const k: string = "x"; let r = w(new C()); try { a[k] = 3; } catch (e: any) { r += "|" + (e instanceof TypeError) + " " + e.message; } return r + "|" + a.x; }
            """, "Cannot set property x of #<C> which has only a getter|true Cannot set property x of #<C> which has only a getter|1" },
        { "this_and_virtual", """
            class B { seen: string = ""; constructor() { const self: any = this; this.seen = self.x; } get x(): string { return "B"; } }
            class D extends B { v: string = "D"; get x(): string { const f = () => this.v; return "d" + f(); } }
            export function run(): string { const a: any = new D(); return a.seen + " " + a.x; }
            """, "dundefined dD" },
        { "throwing", """
            class C { log: string = ""; get x(): number { try { throw new Error("get"); } finally { this.log += "fg;"; } } set x(v: number) { try { throw new Error("set"); } finally { this.log += "fs;"; } } }
            export function run(): string { const a: any = new C(); let r = ""; try { r += a.x; } catch (e: any) { r += e.message; } try { a.x = 1; } catch (e: any) { r += e.message; } return r + " " + a.log; }
            """, "getset fg;fs;" },
        { "setter_try_finally_return", """
            class C { log: string = ""; set x(v: number) { try { return; } finally { this.log += "f"; } } }
            export function run(): string { const a: any = new C(); const t = [1, (a.x = 3), 2]; return t.join(",") + a.log; }
            """, "1,3,2f" },
        { "setter_value", """
            class C { set x(v: number) { } }
            export function run(): string { const a: any = new C(); const k: string = "x"; const p = (a.x = 3); const q = (a[k] = 4); return p + " " + q; }
            """, "3 4" },
        { "error_subclass", """
            class E extends Error { get code(): number { return 7; } get message(): string { return "m"; } }
            class F extends E {}
            export function run(): string { try { throw new F(); } catch (e: any) { return "" + e.code + " " + e.message + " " + String(e instanceof Error); } return ""; }
            """, "7 m true" },
        { "local_generic_expression", """
            class G<T> { constructor() {} get x(): number { return 2; } }
            const K = class { get x(): number { return 3; } };
            class S extends G<number> {}
            export function run(): string { class L { get x(): number { return 1; } } const a: any = new L(); const b: any = new G<string>(); const k: any = new K(); return a.x + " " + b.x + " " + k.x; }
            """, "1 2 3" },
        { "generator_and_callback", """
            class C { get x(): number { return 4; } }
            function* g(a: any) { yield a.x; yield a["x"]; }
            export function run(): string { const items: any[] = [new C(), new C()]; let r = ""; for (const v of g(items[0])) r += v; return r + items.map((i: any) => i.x).join("-"); }
            """, "444-4" },
        { "instanceof_declared", """
            class C { get x(): number { return 4; } }
            export function run(): string { const a: any = new C(); return (a instanceof C) + " " + a.x; }
            """, "true 4" },
        { "private_not_by_name", """
            class C { get #v(): number { return 1; } get w(): number { return this.#v; } }
            export function run(): string { const a: any = new C(); return String(a["#v"]) + " " + String(a.v) + " " + a.w; }
            """, "undefined undefined 1" },
        { "static_not_from_instance", """
            class S { static n: number = 0; static get x(): number { return 1; } static set y(v: number) { S.n = v; } get z(): number { return 2; } }
            export function run(): string { const a: any = new S(); const r = a.x; a.y = 5; return String(r) + " " + S.n + " " + a.y + " " + a.z; }
            """, "undefined 0 5 2" },
        { "literals_unmarked", """
            class C { get zz(): number { return 42; } set a(v: number) { } }
            export function run(): string { const o: any = {}; o.a = 5; const j: any = JSON.parse("{\"b\":1}"); return String(o.zz) + " " + o.a + " " + String(j.zz) + " " + (new C() as any).zz; }
            """, "undefined 5 undefined 42" },
        { "own_field_wins", """
            class C { y: number = 1; get x(): number { return 2; } }
            export function run(): string { const a: any = new C(); a.y = 3; return a.y + " " + a.x; }
            """, "3 2" },
        { "abstract_field_by_accessor", """
            abstract class B { abstract x: number; read(): number { return this.x; } }
            class C extends B { get x(): number { return 6; } }
            export function run(): string { return "" + new C().read(); }
            """, "6" },
        { "typed_override_read", """
            class B { n: number = 1; get x(): string { return "B"; } set x(v: string) { this.n = 10; } get k(): number { return 1; } show(): string { return this.x + this.k; } write(): void { this.x = "w"; } }
            class D extends B { get x(): string { return "D"; } set x(v: string) { this.n = 20; } get k(): number { return 2; } }
            export function run(): string { const b: B = new D(); b.x = "q"; const n = b.n; b.write(); const { x } = b; return b.x + " " + b?.x + " " + x + " " + b.show() + " " + n + " " + b.n; }
            """, "D D D D2 20 20" },
        { "typed_override_grandchild", """
            class B { n: number = 1; get x(): string { return "B"; } set x(v: string) { this.n = 10; } get k(): number { return 1; } show(): string { return this.x + this.k; } write(): void { this.x = "w"; } }
            class M extends B {} class D extends M { get x(): string { return "D"; } set x(v: string) { this.n = 30; } } class E extends D {}
            function f(m: M): string { m.x = "1"; return m.x + m.n; }
            export function run(): string { return f(new M()) + " " + f(new D()) + " " + f(new E()) + " " + new E().show(); }
            """, "B10 D30 D30 D1" },
        { "typed_override_getter_only", """
            class B { n: number = 1; get x(): string { return "B"; } set x(v: string) { this.n = 10; } get k(): number { return 1; } show(): string { return this.x + this.k; } write(): void { this.x = "w"; } }
            class D extends B { get x(): string { return "D"; } }
            export function run(): string { const b: B = new D(); let r = b.x; try { b.x = "q"; } catch (e: any) { r += " " + e.message; } return r + " " + b.n; }
            """, "D Cannot set property x of #<D> which has only a getter 1" },
        { "typed_override_setter_only", """
            class B { n: number = 1; get x(): string { return "B"; } set x(v: string) { this.n = 10; } get k(): number { return 1; } show(): string { return this.x + this.k; } write(): void { this.x = "w"; } }
            class D extends B { set x(v: string) { this.n = 40; } }
            export function run(): string { const b: B = new D(); b.x = "q"; return String(b.x) + " " + b.n; }
            """, "undefined 40" },
        { "typed_override_generic", """
            class B { n: number = 1; get x(): string { return "B"; } set x(v: string) { this.n = 10; } get k(): number { return 1; } show(): string { return this.x + this.k; } write(): void { this.x = "w"; } }
            class D extends B { get x(): string { return "D"; } set x(v: string) { this.n = 50; } }
            function f<T extends B>(t: T): string { t.x = "1"; return t.x + t.n; }
            export function run(): string { return f(new B()) + " " + f(new D()); }
            """, "B10 D50" },
        { "typed_override_compound", """
            class B { n: number = 1; get x(): number { return this.n; } set x(v: number) { this.n = v; } bump(): void { this.x += 1; } }
            class D extends B { get x(): number { return this.n * 100; } set x(v: number) { this.n = v + 1; } }
            export function run(): string { const b: B = new D(); b.x += 5; const first = b.n; b.bump(); return first + " " + b.n + " " + b.x; }
            """, "106 10602 1060200" },
        { "typed_override_this_element", """
            class B { get x(): string { return "B"; } read(): string { return "" + this["x"] + String(this?.x); } }
            class D extends B { get x(): string { return "D"; } }
            export function run(): string { return new B().read() + new D().read(); }
            """, "BBDD" },
        { "abstract_typed", """
            abstract class B { abstract get x(): number; abstract set x(v: number); twice(): number { this.x = this.x * 2; return this.x; } }
            class C extends B { n: number = 3; get x(): number { return this.n; } set x(v: number) { this.n = v; } }
            export function run(): string { const b: B = new C(); b.x = 4; const t = b.twice(); const { x } = b; return t + " " + b.x + " " + b?.x + " " + x; }
            """, "8 8 8 8" },
        { "typed_dot_override", """
            class B { get tag(): any { return (s: any) => "B"; } }
            class D extends B { get tag(): any { return (s: any) => "D"; } }
            export function run(): string { const b: B = new D(); const o: B = new B(); return `${b.tag`q`} ${o.tag`q`}`; }
            """, "D B" },
        { "uint8_length_inner_override", """
            class B { get size(): number { return 1; } get length(): number { return this.size; } }
            class D extends B { get size(): number { return 3; } }
            export function run(): string { const d = new D(); const u = new Uint8Array(d); return u.length + " " + d.length; }
            """, "3 3" },
        { "uint8_length_override", """
            class B { get length(): number { return 1; } }
            class D extends B { get length(): number { return 2; } }
            export function run(): string { const d: B = new D(); const u = new Uint8Array(new D()); return u.length + " " + d.length; }
            """, "2 2" },
        { "object_assign_target", """
            class C { n: number = 1; log: string = ""; get x(): number { this.log += "g;"; return this.n; } set x(v: number) { this.log += "s" + v + ";"; this.n = v; } }
            export function run(): string { const a: any = new C(); const r: any = Object.assign(a, { x: 3, z: 1 }, { x: 4 }); return a.n + " " + a.x + " " + a.z + " " + String(r === a) + " " + a.log; }
            """, "4 4 1 true s3;s4;g;" },
        { "object_assign_getter_only", """
            class C { get x(): number { return 1; } }
            export function run(): string { const a: any = new C(); try { Object.assign(a, { y: 2, x: 3 }); } catch (e: any) { return e.message + " " + a.y; } return "no"; }
            """, "Cannot set property x of #<C> which has only a getter 2" },
        { "computed_rest", """
            class C { n: number = 1; log: string = ""; get x(): number { this.log += "g;"; return this.n; } set x(v: number) { this.log += "s" + v + ";"; this.n = v; } }
            export function run(): string { const a: any = new C(); const k: string = "x"; const { [k]: v, ...rest } = a; return v + " " + JSON.stringify(Object.keys(rest)) + " " + a.log; }
            """, "1 [\"n\",\"log\"] g;" },
        { "call_getter_result", """
            class C { n: number = 5; get f(): any { return (v: number) => v + this.n; } get g(): any { return 3; } }
            interface I { f(v: number): number }
            function h(i: I): number { return i.f(1); }
            export function run(): string { const a: any = new C(); const c = new C(); let r = String(a.f(2)) + " " + String(c.f(3)) + " " + String(a["f"](4)); try { a.g(); } catch (e: any) { r += " " + String(e instanceof TypeError); } return r; }
            """, "7 8 9 true" },
        { "call_getter_result_override", """
            class B { get f(): any { return (s: string) => "B" + s; } call(): string { return this.f("!"); } }
            class D extends B { get f(): any { return (s: string) => "D" + s; } }
            export function run(): string { const b: B = new D(); return b.f("?") + b.call(); }
            """, "D?D!" },
        { "tag_through_getter", """
            class C { get t(): any { return (s: any, v: any) => "t" + v; } }
            export function run(): string { const a: any = new C(); const k: string = "t"; const c = new C(); const d: C = c; return a.t`q${1}` + a[k]`q${2}` + d.t`q${3}` + d["t"]`q${4}`; }
            """, "t1t2t3t4" },
        { "logical_any_short_circuit", """
            class C { a: number = 1; z: number = 0; log: string = ""; get x(): number { this.log += "g;"; return this.a; } set x(v: number) { this.log += "s" + v + ";"; this.a = v; } get y(): number { this.log += "G;"; return this.z; } set y(v: number) { this.log += "S" + v + ";"; this.z = v; } get ro(): number { return 1; } }
            export function run(): string { const a: any = new C(); const k: string = "y"; a.x ||= 5; a.y &&= 6; a[k] &&= 7; a.x ??= 8; a.ro ||= 9; a.y ||= 3; a[k] &&= 4; return a.a + " " + a.z + " " + a.log; }
            """, "1 4 g;G;G;g;G;S3;G;S4;" },
        { "logical_typed", """
            class C { a: number = 1; z: number = 0; log: string = ""; get x(): number { this.log += "g;"; return this.a; } set x(v: number) { this.log += "s" + v + ";"; this.a = v; } get y(): number { this.log += "G;"; return this.z; } set y(v: number) { this.log += "S" + v + ";"; this.z = v; } get ro(): number { return 1; } }
            export function run(): string { const c = new C(); const p = c.x ||= 5; const q = c.y ||= 6; const r = c.y &&= 7; c.x ??= 2; return p + " " + q + " " + r + " " + c.log; }
            """, "1 6 7 g;G;S6;G;S7;g;" },
        { "logical_receiver_once", """
            class C { a: number = 1; z: number = 0; log: string = ""; get x(): number { this.log += "g;"; return this.a; } set x(v: number) { this.log += "s" + v + ";"; this.a = v; } get y(): number { this.log += "G;"; return this.z; } set y(v: number) { this.log += "S" + v + ";"; this.z = v; } get ro(): number { return 1; } }
            class H { n: number = 0; c: C = new C(); get inner(): C { this.n++; return this.c; } }
            export function run(): string { const h = new H(); h.inner.y ||= 2; h.inner.y ||= 3; return h.n + " " + h.c.log; }
            """, "2 G;S2;G;" },
        { "logical_plain_objects", """
            export function run(): string { const o: any = { a: 0, b: 1 }; o.a ||= 5; o.b ||= 9; o["a"] &&= 3; o.c ??= 4; const arr: any[] = [0, 2]; arr[0] ||= 7; arr[1] ||= 8; return JSON.stringify(o) + JSON.stringify(arr); }
            """, "{\"a\":3,\"b\":1,\"c\":4}[7,2]" },
        { "update_typed_accessor", """
            class C { a: number = 1; z: number = 0; log: string = ""; get x(): number { this.log += "g;"; return this.a; } set x(v: number) { this.log += "s" + v + ";"; this.a = v; } get y(): number { this.log += "G;"; return this.z; } set y(v: number) { this.log += "S" + v + ";"; this.z = v; } get ro(): number { return 1; } }
            export function run(): string { const c = new C(); const p = c.x++; const q = ++c.x; c.x--; const r = --c.x; return p + " " + q + " " + r + " " + c.a + " " + c.log; }
            """, "1 3 1 1 g;s2;g;s3;g;s2;g;s1;" },
        { "update_typed_override", """
            class B { n: number = 0; get x(): number { return this.n; } set x(v: number) { this.n = v; } bump(): void { this.x++; } }
            class D extends B { get x(): number { return this.n; } set x(v: number) { this.n = v * 10; } }
            export function run(): string { const b: B = new D(); b.x++; b.bump(); return "" + b.x; }
            """, "110" },
        { "update_static_and_private", """
            class S { static n: number = 1; static get x(): number { return S.n; } static set x(v: number) { S.n = v; } p: number = 3; get #v(): number { return this.p; } set #v(k: number) { this.p = k; } up(): number { this.#v++; this.#v ||= 9; return this.p; } }
            export function run(): string { S.x++; ++S.x; S.x ||= 50; S.x &&= S.x + 1; return S.n + " " + new S().up(); }
            """, "4 4" },
        { "update_abstract", """
            abstract class B { abstract get x(): number; abstract set x(v: number); bump(): number { this.x++; this.x ||= 100; return this.x; } }
            class C extends B { n: number = -1; get x(): number { return this.n; } set x(v: number) { this.n = v; } }
            export function run(): string { return "" + new C().bump(); }
            """, "100" },
        { "static_bracket", """
            class S { static f: number = 4; static n: number = 0; static get x(): number { return 3; } static set y(v: number) { S.n = v; } static get y(): number { return S.n; } static m(a: number): number { return a + S.f; } private static p: number = 9; static q(): number { return S["p"]; } }
            class T extends S {}
            export function run(): string { const a = S["x"] + T["x"] + S["f"]; S["y"] = 5; S["y"] += 2; S["y"]++; T["y"] ||= 40; S["f"] = 10; ++S["f"]; return a + " " + S.n + " " + S.f + " " + S["m"](1) + " " + T["m"](2) + " " + S.q() + " " + S?.["f"]; }
            """, "10 8 11 12 13 9 11" },
    };

    [Theory, MemberData(nameof(Routes))]
    public void RoutesMatchNodeBeforeAndAfterSerialization(string name, string source, string expected)
    {
        var image = Compile(source);
        Assert.True(Run(image) == expected, name + ": " + Run(image));
        Assert.Equal(expected, Run(RoundTrip(image)));
    }

    // The setter leaves through `return` inside `try`: its `finally` runs and the store keeps its value.
    // Repeated on one image and on fresh ones because the effect was reported missing once under load.
    [Fact]
    public void SetterReturningThroughFinallyIsStable()
    {
        const string source = """
            class C { log: string = ""; set x(v: number) { try { return; } finally { this.log += "f"; } } }
            export function run(): string { const a: any = new C(); const t = [1, (a.x = 3), 2]; return t.join(",") + a.log; }
            """;
        for (int build = 0; build < 20; build++)
        {
            var image = Compile(source);
            for (int round = 0; round < 50; round++)
                Assert.Equal("1,3,2f", Run(image));
            Assert.Equal("1,3,2f", Run(RoundTrip(image)));
        }
    }

    [Fact]
    public void BracketAccessOfAnUndeclaredStaticKeyStaysUndefined()
    {
        var image = Compile("class S { static f: number = 4; } export function run(): string { const v: any = S[\"nope\"]; return String(v === undefined); }");
        Assert.Equal("true", Run(image));
    }

    [Theory]
    [InlineData("get x(): number { return a.x; }", "a.x")]
    [InlineData("set x(v: number) { a.x = v; }", "a.x = 1")]
    [InlineData("get x(): number { const k: string = \"x\"; return a[k]; }", "a[\"x\"]")]
    public void AccessorRecursionByNameIsACatchableRangeError(string member, string use)
    {
        var image = Compile("const a: any = { x: 0 }; class C { " + member.Replace("a.x", "(this as any).x").Replace("a[k]", "(this as any)[k]") +
            " } export function run(): string { const a: any = new C(); try { " + use + "; } catch (e: any) { return \"\" + (e instanceof RangeError); } return \"no\"; }");
        Assert.Equal("true", Run(image));
        string? onSmallStack = null;
        var thread = new Thread(() => onSmallStack = Run(image), 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Equal("true", onSmallStack);
    }

    [Fact]
    public void GetterLoopRespectsTheInstructionBudget()
    {
        var image = Compile("class C { get x(): number { return 1; } } export function run(): string { const a: any = new C(); let n = 0; while (true) { n += a.x; } }");
        var vm = new Interpreter(new VMRuntimeLimits { MaximumInstructions = 100_000 });
        var error = Assert.ThrowsAny<Exception>(() => vm.Execute(image, "run"));
        Assert.Contains("limit", error.Message);
    }

    [Fact]
    public void HostObjectsNamedLikeTheClassDoNotRunAccessors()
    {
        var image = Compile("class C { get x(): number { return 1; } } export function run(a: any): string { new C(); return \"\" + a.x; }");
        Assert.Equal("undefined", Text(new Interpreter().Execute(image, "run", [TsValue.FromObject(new TsObject("C"))])));
    }

    // An image compiled before this feature has no accessor marks and keeps its behaviour.
    [Fact]
    public void ImagesWithoutTheMarkDoNotDispatchByName()
    {
        var image = Compile("""
            class C { n: number = 0; get x(): number { return 1; } static set y(v: number) { } }
            export function run(): string { const c = new C(); const a: any = c; const r = "" + a.x; a.x = 9; return r + " " + a.x + " " + c.x; }
            """);
        var old = new BytecodeModule(image.Name, image.Functions.Where(f => !f.Name.Contains("TSNET.", StringComparison.Ordinal))
            .Select(f => new BytecodeFunction(f.Name, f.Instructions,
            f.ParameterCount, f.LocalCount, f.IsAsync, f.StringConstants.Where(s => !s.StartsWith('')).ToArray(),
            f.IntegerConstants, f.DoubleConstants, f.DecimalConstants)).ToArray());
        Assert.Equal("undefined 9 1", Run(old));
    }

    [Theory]
    [InlineData("const a: any = new S(); return a.x + \" \" + a.read();", "1 1")]
    [InlineData("const a: any = new S(); a.v = 3; return \"\" + a.n;", "3")]
    public async Task AccessorsOfABaseInAnotherModuleAreInherited(string body, string expected)
    {
        Assert.Equal(expected, await RunAsync(
            ("base.ts", "export class B { n: number = 0; get x(): number { return 1; } set v(k: number) { this.n = k; } read(): number { const self: any = this; return self.x; } }"),
            ("child.ts", "import { B } from \"./base\"; export class C extends B { }"),
            ("app.ts", "import { C } from \"./child\"; class S extends C { read(): number { const self: any = this; return self.x; } } export function run(): string { " + body + " }")));
    }

    // These sites run the accessor from native code: the recursion is bounded by the native re-entry
    // limit and by the real stack of the host thread.
    [Theory]
    [InlineData("set x(v: any) { Object.assign(this, { x: v }); }", "Object.assign(a, { x: 1 });")]
    [InlineData("get x(): any { const k: string = \"x\"; const { [k]: v, ...r } = this as any; return v; }", "a.x;")]
    [InlineData("get x(): any { return (this as any).x(); }", "a.x();")]
    [InlineData("get x(): any { return (this as any).x`q`; }", "a.x`q`;")]
    public void NativeReentryRecursionIsACatchableRangeError(string member, string use)
    {
        var image = Compile("class C { " + member + " } export function run(): string { const a: any = new C(); try { " + use +
            " } catch (e: any) { return \"\" + (e instanceof RangeError); } return \"no\"; }");
        Assert.Equal("true", Run(image));
        foreach (int stack in new[] { 256 * 1024, 1024 * 1024 })
        {
            string? result = null;
            var thread = new Thread(() => result = Run(image), stack);
            thread.Start();
            thread.Join();
            Assert.Equal("true", result);
        }
    }

    [Fact]
    public void OverriddenRecursionThroughATypedAccessIsACatchableRangeError()
    {
        var image = Compile("""
            class B { get x(): number { return 1; } }
            class D extends B { get x(): number { const self: B = this; return self.x; } }
            export function run(): string { const b: B = new D(); try { b.x; } catch (e: any) { return "" + (e instanceof RangeError); } return "no"; }
            """);
        Assert.Equal("true", Run(image));
    }

    [Fact]
    public async Task OverridesAcrossModulesReachTypedAccessesOfTheBaseModule()
    {
        Assert.Equal("B/1 D/2 D D", await RunAsync(
            ("base.ts", """
                export class Base { get x(): string { return "B"; } get k(): number { return 1; } both(): string { return this.x + "/" + this.k; } }
                export function read(b: Base): string { return b.x; }
                """),
            ("app.ts", """
                import { Base, read } from "./base";
                class Derived extends Base { get x(): string { return "D"; } get k(): number { return 2; } }
                export function run(): string { const d = new Derived(); return new Base().both() + " " + d.both() + " " + read(d) + " " + d.x; }
                """)));
    }

    [Fact]
    public async Task ReloadingOnlyTheSubclassAddsItsOverrideToTypedAccesses()
    {
        var dir = Directory.CreateTempSubdirectory("ts-rt87-");
        try
        {
            void Write(string name, string text) => File.WriteAllText(Path.Combine(dir.FullName, name + ".ts"), text);
            Write("base", "export class Base { get x(): number { return 1; } } export function read(b: Base): number { return b.x; }");
            Write("child", "import { Base } from \"./base\"; export class Child extends Base { }");
            Write("app", "import { read } from \"./base\"; import { Child } from \"./child\"; export function run(): string { const c: any = new Child(); return \"\" + read(new Child()) + c.x; }");
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            Assert.Equal("11", await runtime.InvokeAsync<string>("app", "run"));
            Write("child", "import { Base } from \"./base\"; export class Child extends Base { get x(): number { return 2; } }");
            Assert.True(await runtime.ReloadAsync(Path.Combine(dir.FullName, "child.ts")));
            Assert.Equal("22", await runtime.InvokeAsync<string>("app", "run"));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task ReloadingABaseThatGainsAnAccessorReachesAnUnchangedSubclass()
    {
        var dir = Directory.CreateTempSubdirectory("ts-rt87-");
        try
        {
            void Write(string name, string text) => File.WriteAllText(Path.Combine(dir.FullName, name + ".ts"), text);
            Write("base", "export class Base { }");
            Write("child", "import { Base } from \"./base\"; export class Child extends Base { }");
            Write("app", "import { Child } from \"./child\"; export function run(): string { const c: any = new Child(); return \"\" + c.x; }");
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            Assert.Equal("undefined", await runtime.InvokeAsync<string>("app", "run"));
            Write("base", "export class Base { get x(): number { return 7; } }");
            Assert.True(await runtime.ReloadAsync(Path.Combine(dir.FullName, "base.ts")));
            Assert.Equal("7", await runtime.InvokeAsync<string>("app", "run"));
        }
        finally { dir.Delete(recursive: true); }
    }

    private static BytecodeModule Compile(string source)
    {
        var dir = Directory.CreateTempSubdirectory("ts-rt87-");
        try
        {
            var path = Path.Combine(dir.FullName, "app.ts");
            File.WriteAllText(path, source);
            var compilation = new TypeScriptCompilation(dir.FullName, new Dictionary<string, Symbol>());
            compilation.AddSourceFile(path);
            var result = compilation.Compile();
            Assert.False(compilation.Diagnostics.HasErrors,
                string.Join(Environment.NewLine, compilation.Diagnostics.All.Select(d => d.Message)));
            return Assert.Single(result.Values).Bytecode;
        }
        finally { dir.Delete(recursive: true); }
    }

    private static BytecodeModule RoundTrip(BytecodeModule image)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, image);
        stream.Position = 0;
        return BytecodeSerializer.Deserialize(stream);
    }

    private static string Run(BytecodeModule image) => Text(new Interpreter().Execute(image, "run"));

    private static string Text(TsValue? value) => Assert.IsType<TsStringValue>(value).Value;
}
