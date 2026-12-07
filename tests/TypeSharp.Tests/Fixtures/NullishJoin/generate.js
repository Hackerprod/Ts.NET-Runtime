// Generator of cases.jsonl, the oracle fixture of RT-135b (differential test of the type of `a ?? b`).
// Usage: node generate.js [outFile]
// Needs the `typescript` package (5.9.3) and node; point TSDIR at the package directory when it is not
// resolvable from here. The xUnit test only reads cases.jsonl, it needs neither node nor tsc.
// Line 1 of the output is the header (tool versions and the shared prelude); each other line is one program:
// {"id", "body", "tsc": "" when tsc 5.9.3 --strict accepts it or the diagnostic codes, "node": the output of main(),
//  "tags": [...]}. The program is prelude + body. The tags are computed here (axes of the program plus questions asked to
// the tsc checker, such as "does a typeof guard narrow `w` to never"); known-limits.tsv claims disagreements by tag, never
// by the spelling of an id. Selection is deterministic: the curated programs (EXTRA), the exhaustive families (FAMILIES:
// the shapes that regressed or stayed open in the RT-135b review), then every (left, right, order) pair of the main matrix
// once with a form, a position and a consumer chosen by rotation among the consumers tsc accepts, and a third of the pairs
// also with a consumer tsc rejects.
"use strict";
const fs = require("fs"), path = require("path"), vm = require("vm");
const ts = require(process.env.TSDIR || "typescript");
const out = process.argv[2] || path.join(__dirname, "cases.jsonl");

const prelude = `class P { p = 1; }
class Q extends P { q = 2; }
class SA { a = 1; }
class SB { b = "q"; }
function bigN(): number { return 4294967296; }
function strv(): string { return "ab"; }
function mk(): string | number | undefined { return "mk"; }
function anyv(): any { return 3; }
function fail(): never { throw new Error("x"); }
function pass<T>(x: T): T { return x; }
function lit(): "a" | "b" { return "a"; }
function must<T>(v: T | null): T { if (v === null) throw new Error("null"); return v; }
function run<T>(f: () => T): T { return f(); }
function decs(): string | null { return "ab"; }
function takesNum(x: number): string { return "n" + (x + 1); }
interface OptA { a: number; b?: number }
interface ShA { kind: string; area(): number }
class SqA implements ShA { kind = "sq"; side = 2; area(): number { return 4; } }
function shv(): ShA { return { kind: "q", area: () => 3 }; }
function sqv(): SqA { return new SqA(); }
interface Cfg { retries: number; name: string }
const DEF: Cfg = { retries: 3, name: "d" };
function mkCfg(): Cfg { return { retries: 5, name: "m" }; }
interface Hd { name: string; run(x: number): string }
class Kc { x = 1; m(): string { return "k" + this.x; } }
class BoxG<T> { constructor(public v: T) {} get(): T { return this.v; } }
function show(x: unknown): string {
  return typeof x === "string" ? "s:" + x : typeof x === "number" ? "n:" + x : typeof x === "bigint" ? "b:" + x :
    typeof x === "boolean" ? "t:" + x : x === null ? "null" : x === undefined ? "undef" : Array.isArray(x) ? "arr" :
    typeof x === "function" ? "fn" : "obj";
}
`;

// ---- left operands: name, declared type of `a`, argument expressions, options. `expr` is the left expression ("a" by default),
// `cls`/`prop` name a class / property the consumers `instanceof` / `in` can test.
const L = (name, type, values, o = {}) => ({ name, type, values, expr: "a", ...o });
const LEFTS = [
  L("numU", "number | undefined", ["undefined", "0", "4294967296", "5"]),
  L("strU", "string | undefined", ["undefined", '""', '"x"']),
  L("boolU", "boolean | undefined", ["undefined", "false", "true"]),
  L("bigU", "bigint | undefined", ["undefined", "0n", "5n"]),
  L("numNull", "number | null", ["null", "0", "1.5"]),
  L("strNumU", "string | number | undefined", ["undefined", '"z"', "5", "4294967296"]),
  L("unknown", "unknown", ["undefined", "null", "5", '"s"', "[1]"]),
  L("any", "any", ["undefined", "0", '"5"', "[1]"]),
  L("litU", '"a" | "b" | undefined', ["undefined", '"a"', '"b"']),
  L("numLitU", "1 | 2 | undefined", ["undefined", "1", "2"]),
  L("clsU", "P | undefined", ["undefined", "new P()", "new Q()"], { cls: "P" }),
  L("objU", "{ x: number } | { y: string } | undefined", ["undefined", "{ x: 4294967296 }", '{ y: "s" }'], { prop: "x" }),
  L("arrU", "number[] | undefined", ["undefined", "[]", "[1, 2]", "[4294967296]"]),
  L("tupU", "[number, string] | undefined", ["undefined", '[1, "a"]']),
  L("fnU", "(() => number) | undefined", ["undefined", "() => 4294967296"]),
  L("numNN", "number", ["0", "4294967296"]),
  L("strNN", "string", ['""', '"x"']),
  L("nullL", "null", ["null"]),
  L("undefL", "undefined", ["undefined"]),
  L("shU", "ShA | undefined", ["undefined", "shv()", "new SqA()"], { cls: "SqA", prop: "kind" }),
  L("sqU", "SqA | undefined", ["undefined", "new SqA()"], { cls: "SqA", prop: "kind" }),
  L("setU", "Set<number> | undefined", ["undefined", "new Set<number>([1])"]),
  L("mapU", "Map<string, number> | undefined", ["undefined", 'new Map<string, number>([["k", 1]])']),
  L("boxU", "BoxG<number> | undefined", ["undefined", "new BoxG<number>(4294967296)"]),
  L("optU", "OptA | undefined", ["undefined", "{ a: 1 }", "{ a: 4294967296, b: 3 }"], { prop: "a" }),
  L("arr2U", "number[][] | undefined", ["undefined", "[[1]]"]),
  L("unionArrU", "(string | number)[] | undefined", ["undefined", '["a", 1]']),
  L("tOpt", "{ opt?: number }", ["{}", "{ opt: 0 }", "{ opt: 4294967296 }"], { expr: "a.opt" }),
  L("lenInt", "number[] | undefined", ["undefined", "[]", "[1, 2]"], { expr: "a?.length", int32: true }),
  L("indexInt", "string | undefined", ["undefined", '"abx"', '"q"'], { expr: 'a?.indexOf("x")', int32: true }),
  L("charInt", "string | undefined", ["undefined", '"A"', '""'], { expr: "a?.charCodeAt(0)", int32: true }),
  L("mapGetInt", "Map<string, number> | undefined", ["undefined", 'new Map<string, number>([["k", 2147483647]])'], { expr: 'a?.get("k")', int32: true }),
];
const LEFT = Object.fromEntries(LEFTS.map((l) => [l.name, l]));

// ---- right operands: name, expression, options (`cls`, `prop`, `own`: only paired with the lefts listed).
const R = (name, expr, o = {}) => ({ name, expr, ...o });
const RIGHTS = [
  R("zero", "0"), R("big", "4294967296"), R("str", '"d"'), R("bool", "true"), R("undef", "undefined"), R("null", "null"),
  R("bigint", "5n"), R("emptyArr", "[]"), R("arr12", "[1, 2]"), R("objN", "{ n: 1 }", { prop: "n" }), R("newP", "new P()", { cls: "P" }),
  R("fn", "(() => 1)"), R("condMix", '(c ? 1 : "q")'), R("negFloat", "-1.5"), R("mk", "mk()"),
  R("arrX", '["x"]'), R("objA", "{ a: 1 }", { prop: "a" }), R("newSet", "new Set()"), R("newMap", "new Map()"), R("newSq", "new SqA()", { cls: "SqA", prop: "kind" }),
  R("shv", "shv()", { prop: "kind" }), R("runAb", 'run(() => "ab")'), R("mustDecs", "must(decs())"), R("fail", "fail()"), R("lit", "lit()"),
  R("spreadDef", "{ ...DEF }", { prop: "name" }), R("methodLit", '{ name: "d", run: (x: number) => "r" + x }', { prop: "name" }),
  R("arrStrv", "[strv()]"), R("objStrv", "{ x: strv() }", { prop: "x" }), R("newBox", "new BoxG(1)", { cls: "BoxG" }),
];
const RIGHT = Object.fromEntries(RIGHTS.map((r) => [r.name, r]));
// ---- forms: (l, r) => the expression that defines `w`; `own` forms build statements instead.
const FORMS = [
  ["nn", (l, r) => ({ e: `${l} ?? ${r}` })],
  ["chain", (l, r) => ({ e: `${l} ?? ${r} ?? "z"` })],
  ["condLeft", (l, r) => ({ e: `(c ? ${l} : ${r}) ?? "z"` })],
  ["condRight", (l, r) => ({ e: `${l} ?? (c ? ${r} : "z")` })],
  ["condOuter", (l, r) => ({ e: `c ? (${l} ?? ${r}) : "z"` })],
  ["or", (l, r) => ({ e: `${l} || ${r}` })],
  ["and", (l, r) => ({ e: `${l} && ${r}` })],
  ["assign", (l, r, lt, left) => ({ stmt: left.expr === "a" ? `let x: ${left.type} = a; x ??= ${r}; const w = x;` : `let x = ${l}; x ??= ${r}; const w = x;` })],
  ["index", (l, r) => ({ e: `[${l} ?? ${r}][0]` })],
  ["swapped", (l, r) => ({ e: `(c ? ${r} : undefined) ?? ${l}` })],
  ["cond", (l, r) => ({ e: `c ? ${l} : ${r}` })],
];
const POSITIONS = [
  ["const", (e) => `const w = ${e};`],
  ["arg", (e) => `const w = pass(${e});`],
  ["iife", (e) => `const w = (() => ${e})();`],
  ["prop", (e) => `const w = { k: ${e} }.k;`],
];

// ---- consumers of `w`: (left, right) => statements that return a string.
const hint = (left, right, key, d) => right[key] ?? left[key] ?? d;
const CLASSPROP = { P: "p", Q: "q", SA: "a", SB: "b", SqA: "side", BoxG: "v" };
const CONSUMERS = [
  ["show", () => "return show(w);"],
  ["add", () => "return show(w + 1);"],
  ["mul", () => "return show(w * 2);"],
  ["length", () => "return show(w.length);"],
  ["typeof", () => 'return typeof w === "number" ? show(w + 1) : typeof w === "string" ? show(w.length) : show(w);'],
  ["in", (l, r) => { const p = hint(l, r, "prop", "x"); return `return "${p}" in w ? show(w.${p}) : show(w);`; }],
  ["instanceof", (l, r) => { const k = hint(l, r, "cls", "P"); return `return w instanceof ${k} ? show(w.${CLASSPROP[k]}) : show(w);`; }],
  ["forof", () => "let n = 0; for (const x of w) { n++; } return show(n);"],
  ["index", () => "return show(w[0]);"],
  ["call", () => 'return typeof w === "function" ? show(w(1)) : show(w);'],
  ["tmpl", () => "return show(`<${w}>`);"],
  ["concat", () => 'return show("k" + w);'],
  ["upper", () => "return show(w.toUpperCase());"],
  ["map", () => 'return show(w.map((x) => x).join("-"));'],
  ["size", () => "return show(w.size);"],
  ["addOne", () => "w.add(1); return show(w.size);"],
  ["kind", () => "return show(w.kind.toUpperCase());"],
  ["area", () => "return show(w.kind + w.area());"],
  ["cmp", () => "return show(w < 2);"],
  ["str", () => "return show(String(w));"],
  ["argNum", () => "return show(takesNum(w));"],
  ["switch", () => 'switch (w) { case 1: return "one"; default: return show(w); }'],
  ["addBig", () => "let s = w + 2147483647; s += 2147483647; return show(s);"],
  ["isArray", () => "return Array.isArray(w) ? show(w.length) : show(w);"],
  ["cfg", () => "return show(w.name + (w.retries + 1));"],
  ["runM", () => "return show(w.run(1));"],
  ["callM", () => "return show(w.m());"],
  ["getB", () => "return show(w.b ?? 9);"],
  ["sum", () => "let s = 0; for (const x of w) { s += x; } return show(s);"],
];
const CONS = Object.fromEntries(CONSUMERS.map((c) => [c[0], c]));

function program(left, right, form, pos, cons, top) {
  const f = form[1](left.expr, right.expr, null, left);
  const def = f.stmt ?? pos[1](f.e);
  const body = `${def} ${cons[1](left, right)}`;
  const calls = left.values.flatMap((v) => [`r(${v}, true, true)`, `r(${v}, false, true)`]).join(", ");
  return `${top ?? ""}function f(a: ${left.type}, c: boolean, d: boolean): string { ${body} }
function r(a: ${left.type}, c: boolean, d: boolean): string { try { return f(a, c, d); } catch (e) { return "throw"; } }
export function main(): string { return [${calls}].join("|"); }
`;
}

// Curated programs: every repro of the RT-135b proposal and review (ids x.*). Each one is a complete body.
const calls = (name, args) => args.map((a) => `${name}(${a})`).join(", ");
const full = (top, name, args) => `${top}export function main(): string { return [${calls(name, args)}].join("|"); }\n`;
const EXTRA = [
  ["x.numUndefined.add", full("function f(v: number | undefined): string { return String((v ?? 0) + 1); }\n", "f", ["4294967296", "undefined", "5"])],
  ["x.strNumDefault.typeof", full('function f(v: string | number | undefined): string { const w = v ?? "d"; return typeof w === "number" ? "n" + (w + 1) : w + "!"; }\n', "f", ["5", '"z"', "undefined"])],
  ["x.unionBoth.typeof", full('function f(v: string | number | undefined, d: string | boolean): string { const w = v ?? d; return typeof w === "number" ? "n" + (w + 1) : typeof w === "boolean" ? "b" + w : w + "!"; }\n', "f", ['5, "q"', '"x", "q"', "undefined, true", 'undefined, "s"'])],
  ["x.unresolvedT.member", full('function f(v: string | undefined): string { const w = v ?? run(() => "ab"); return w.toUpperCase(); }\n', "f", ["undefined", '"x"'])],
  ["x.literalWidening.assign", full("function f(a: number | undefined): string { let w = a ?? 0; w = 4294967296; return String(w + 1); }\n", "f", ["undefined", "3"])],
  ["x.objectContext.member", full("function f(o: { a: number[]; b?: string } | undefined): string { const w = o ?? { a: [4294967296] }; return String(w.b ?? \"-\") + w.a[0]; }\n", "f", ["undefined", '{ a: [1], b: "q" }'])],
  ["x.arrayContext.forof", full("function f(a: number[] | undefined, c: boolean): string { const w = (c ? a : undefined) ?? []; let n = 0; for (const x of w) { n += x; } return String(n); }\n", "f", ["[1, 2], true", "[1, 2], false"])],
  ["x.unionRight.add", full('function f(a: string | undefined, c: boolean): string { const w = a ?? (c ? "k" : 5); return typeof w === "number" ? String(w + 1) : w + "!"; }\n', "f", ["undefined, true", "undefined, false", '"v", true'])],
  ["x.unknownLeft.typeof", full('function f(u: unknown): string { const w = u ?? "d"; return typeof w === "string" ? w + "!" : typeof w === "number" ? String(w + 1) : "o"; }\n', "f", ["undefined", "null", "5", '"s"'])],
  ["x.indexRead.add", full("function f(a: number[], i: number): string { return String((a[i] ?? 0) + 1); }\n", "f", ["[4294967296], 0", "[1], 3"])],
  ["x.recordRead.add", full("function f(r: Record<string, number>, k: string): string { return String((r[k] ?? 0) + 1); }\n", "f", ['{ a: 4294967296 }, "a"', '{ a: 1 }, "z"'])],
  ["x.callResult.mul", full("function mkn(a: number | undefined): number | undefined { return a; }\nfunction f(a: number | undefined): string { return String((mkn(a) ?? 0) * 2); }\n", "f", ["4294967296", "undefined"])],
  ["x.nonNullable.add", full("function f(n: number): string { return String((n ?? 0) + 1); }\n", "f", ["4294967296", "0"])],
  ["x.tuple.member", full('function f(t: [number, string] | undefined): string { const w = t ?? [1, "a"]; return w[1] + w[0]; }\n', "f", ["undefined", '[2, "b"]'])],
  ["x.siblings.instanceof", full("function f(x: SA | undefined): string { const w = x ?? new SB(); return w instanceof SA ? String(w.a) : (w as SB).b; }\n", "f", ["undefined", "new SA()"])],
  ["x.optionalLiteral.member", full("interface O1 { a: number; b?: number }\nfunction f(o: O1 | undefined): string { const w = o ?? { a: 1 }; return String(w.a) + String(w.b ?? 9); }\n", "f", ["undefined", "{ a: 2, b: 3 }"])],
  ["x.ifaceClass.member", full("function f(s: ShA | undefined): string { const w = s ?? new SqA(); return w.kind.toUpperCase() + w.area(); }\n", "f", ["undefined", "shv()"])],
  ["x.classIface.member", full("function f(s: SqA | undefined, sh: ShA): string { const w = s ?? sh; return w.kind.toUpperCase() + w.area(); }\n", "f", ["undefined, shv()", "new SqA(), shv()"])],
  ["x.nullishAssign.reject", "function f(a: number | undefined): string { let w0: number | undefined = a; w0 ??= null; return String(w0); }\nexport function main(): string { return f(1); }\n"],
  ["x.nullishAssign.accept", full("function f(a: number | undefined): string { let w0: number | undefined = a; w0 ??= 4294967296; return String(w0); }\n", "f", ["undefined", "1"])],
  ["x.setNew.add", full("function f(m: Set<number> | undefined): string { const w = m ?? new Set(); w.add(1); return String(w.size); }\n", "f", ["undefined", "new Set<number>([5, 6])"])],
  ["x.mapNew.set", full('function f(m: Map<string, number> | undefined): string { const w = m ?? new Map(); w.set("k", 1); return String(w.size); }\n', "f", ["undefined", 'new Map<string, number>([["z", 1]])'])],
  ["x.condSet.add", full("function f(m: Set<number>, c: boolean): string { const w = c ? m : new Set(); w.add(1); return String(w.size); }\n", "f", ["new Set<number>([5, 6]), true", "new Set<number>([5]), false"])],
  ["x.arrDiffElem.join", full('function f(a: number[] | undefined): string { return (a ?? ["x", "y"]).join("-"); }\n', "f", ["undefined", "[1, 2]"])],
  ["x.bigintArr.lambda", full("function f(a: bigint[] | undefined): string { return String((() => a ?? [1n, 2n])().length); }\n", "f", ["undefined", "[1n]"])],
  ["x.productionStats.requested", full("function req(accountId: number | undefined, fallback: number): number { return (accountId ?? 0) === 0 ? fallback : accountId ?? 0; }\nfunction f(a: number | undefined): string { return String(req(a, 99)); }\n", "f", ["undefined", "0", "1", "4294967295", "4294967296", "8589934592"])],
  ["x.productionMatch.count", full("interface Tm { players?: number[] }\nfunction cnt(teams: Tm[] | undefined): number { let count = 0; const safe = teams ?? []; for (let i = 0; i < safe.length; i++) { count += safe[i].players?.length ?? 0; } return count; }\nfunction f(t: Tm[] | undefined): string { return String(cnt(t)); }\n", "f", ["undefined", "[]", "[{ players: [1, 2] }, {}]"])],
  // F1: a declared type parameter is a real type: `number | T`, never silently the left.
  ["x.genericBody.typeofNumber", full('function f<T>(a: number | undefined, d: T): string { const r = a ?? d; return typeof r === "number" ? String(r + 1) : "-1"; }\n', "f<string>", ['undefined, "abc"', '4294967296, "abc"'])],
  ["x.genericBody.typeofLabel", full('function f<T>(a: number | undefined, d: T): string { const r = a ?? d; return typeof r === "number" ? "n" : "other"; }\n', "f<string>", ['undefined, "abc"', "5, \"abc\""])],
  ["x.genericBody.typeofString", full('function f<T>(a: string | undefined, d: T): string { const r = a ?? d; return typeof r === "string" ? r.toUpperCase() : "nonstr"; }\n', "f<number>", ["undefined, 5", '"x", 5'])],
  ["x.genericBody.classField", full('class W<T> { constructor(private d: T) {} get(a: number | undefined): string { const r = a ?? this.d; return typeof r === "number" ? String(r + 1) : "-1"; } }\nfunction f(a: number | undefined): string { return new W<string>("s").get(a); }\n', "f", ["undefined", "4294967296"])],
  ["x.genericBody.conditional", full('function f<T>(a: number | undefined, d: T, c: boolean): string { const r = c ? a : d; return typeof r === "number" ? String((r ?? 0) + 1) : "-1"; }\n', "f<string>", ['undefined, "abc", true', '4294967296, "abc", true'])],
  // F2: spread-only literal
  ["x.spread.only", full("function f(a: Cfg | undefined): string { const w = a ?? { ...DEF }; return w.name + (w.retries + 1); }\n", "f", ["undefined", "mkCfg()"])],
  ["x.spread.extra", full('function f(a: Cfg | undefined): string { const w = a ?? { ...DEF, name: "x" }; return w.name + (w.retries + 1); }\n', "f", ["undefined", "mkCfg()"])],
  ["x.spread.call", full("function f(a: Cfg | undefined): string { const w = a ?? { ...mkCfg() }; return w.name + (w.retries + 1); }\n", "f", ["undefined", "DEF"])],
  // F3: absorption makes instanceof / in after an interface-or-class join loud
  ["x.ifaceInstanceof.narrow", full('function f(a: ShA | undefined): string { const w = a ?? new SqA(); return w instanceof SqA ? "S" + w.side : w.kind; }\n', "f", ["undefined", "shv()"])],
  ["x.ifaceInstanceof.conditional", full('function f(a: ShA, c: boolean): string { const w = c ? a : new SqA(); return w instanceof SqA ? "S" + w.side : w.kind; }\n', "f", ["shv(), true", "shv(), false"])],
  ["x.ifaceIn.narrow", full('interface Nm { name: string }\ninterface Pe { name: string; age: number }\nfunction f(a: Nm | undefined): string { const w = a ?? ({ name: "d", age: 3 } as Pe); return "age" in w ? "a" + w.age : w.name; }\n', "f", ["undefined", '{ name: "q" }'])],
  // F4: interface method against an object literal with an arrow member
  ["x.methodLiteral.arrow", full('function f(a: Hd | undefined): string { const h = a ?? { name: "d", run: (x: number) => "r" + x }; return h.run(1); }\n', "f", ["undefined", '{ name: "q", run: (x: number) => "q" + x }'])],
  ["x.methodLiteral.shorthand", full('function f(a: Hd | undefined): string { const h = a ?? { name: "d", run(x: number) { return "r" + x; } }; return h.run(1); }\n', "f", ["undefined", '{ name: "q", run: (x: number) => "q" + x }'])],
  ["x.methodLiteral.times", full('class Man { legs = 2; walk(): string { return "man"; } }\nfunction f(a: Man | undefined): string { const w = a ?? { legs: 3, walk() { return "tri"; } }; return String(w.legs * 2); }\n', "f", ["undefined", "new Man()"])],
  ["x.methodLiteral.compare", full('class Man { legs = 2; walk(): string { return "man"; } }\nfunction f(a: Man | undefined): string { const w = a ?? { legs: 3, walk() { return "tri"; } }; return w.legs > 2 ? "big" : "small"; }\n', "f", ["undefined", "new Man()"])],
  ["x.methodLiteral.walkPlus", full('class Man { legs = 2; walk(): string { return "man"; } }\nfunction f(a: Man | undefined): string { const w = a ?? { legs: 3, walk() { return "tri"; } }; return w.walk() + w.legs; }\n', "f", ["undefined", "new Man()"])],
  ["x.genericBody.restTruthy", full('function g<T>(x: number | T): string { if (typeof x !== "number") { return x ? "t" : "f"; } return "n"; }\n', "g<string>", ['"a"', '""'])],
  ["x.int64Wrap.map", full("function f(a: number[] | undefined): string { const A: number[] = [1, 2]; const r = a ?? [...A, 4294967296]; return r.map((v) => v * 4294967296).join(\",\"); }\n", "f", ["undefined", "[3]"])],
  ["x.unknownLeft.isArrayString", full('function f(u: unknown): string { const r = u ?? "d"; return Array.isArray(r) ? String(r.length) : "o"; }\n', "f", ["undefined", "[1, 2]", "5"])],
  ["x.methodLiteral.plus", full('class Man { legs = 2; walk(): string { return "man"; } }\nfunction f(a: Man | undefined): string { const w = a ?? { legs: 3, walk() { return "tri"; } }; return w.legs + w.walk(); }\n', "f", ["undefined", "new Man()"])],
  ["x.defaultParam.nullish", full("function mkd(a: number | undefined = undefined, b = a ?? 4294967296) { return b + 1; }\n", "mkd", ["", "1", "undefined, 2"])],
  ["x.typeofParam.litEq", full('function f<T>(x: 0 | T): string { if (typeof x === "number") { return String(x === 0); } return "T"; }\n', "f<number>", ["0", "0.5", "4294967296"])],
  ["x.typeofParam.litNe", full('function f<T>(x: 0 | T): string { if (typeof x === "number") { return String(x !== 0); } return "T"; }\n', "f<number>", ["0", "0.5", "4294967296"])],
  ["x.typeofParam.litAdd", full('function f<T>(x: 1 | T): string { if (typeof x === "number") { return String(x + 1); } return "T"; }\n', "f<number>", ["1", "4294967296"])],
  ["x.typeofParam.litMul", full('function f<T>(x: 1 | T): number { return typeof x === "number" ? x * 100000 : -1; }\n', "f<number>", ["4294967296", "1"])],
  ["x.typeofParam.litTruthy", full('function f<T>(x: 0 | T): string { if (typeof x === "number") { return x ? "tr" : "fa"; } return "T"; }\n', "f<number>", ["0", "1", "0.5"])],
  ["x.methodLiteral.classTarget", full('function f(a: Kc | undefined): string { const w = a ?? { x: 2, m: () => "q" }; return w.m(); }\n', "f", ["undefined", "new Kc()"])],
  // F5: non-literal members of the right literal that disagree with the left
  ["x.wrongMember.array", full("function f(a: number[] | undefined): string { const w = a ?? [strv()]; return String(w.length); }\n", "f", ["undefined", "[1]"])],
  ["x.wrongMember.object", full("function f(a: { x: number } | undefined): string { const w = a ?? { x: strv() }; return String(w.x); }\n", "f", ["undefined", "{ x: 1 }"])],
  // F6: unknown stays unknown
  ["x.unknownArray.isArray", full("function f(u: unknown): string { const w = u ?? []; return Array.isArray(w) ? String(w.length) : \"o\"; }\n", "f", ["undefined", "[1, 2]", "5"])],
  ["x.unknownLeft.toString", full('function f(u: unknown): string { return (u ?? "d").toString(); }\n', "f", ["undefined", "5"])],
  // F7: collections with different arguments
  ["x.setUnrelated.size", full("function f(a: Set<string> | undefined): string { const w = a ?? new Set<number>(); return String(w.size); }\n", "f", ["undefined", 'new Set<string>(["a"])'])],
  ["x.setAnyAbsorbed.add", full('function f(a: Set<number> | undefined): string { const w = a ?? (new Set() as Set<any>); w.add("str"); return String(w.size); }\n', "f", ["undefined", "new Set<number>([1])"])],
  // F9: int32 sources stay int32
  ["x.int32Length.addBig", full("function f(a: number[] | undefined): string { let w = a?.length ?? 0; w += 2147483647; w += 2147483647; return String(w); }\n", "f", ["undefined", "[1, 2]"])],
  ["x.int32Index.addBig", full('function f(s: string | undefined): string { let w = s?.indexOf("x") ?? 2147483647; w += 2147483647; return String(w); }\n', "f", ["undefined", '"abx"'])],
  // controls that must not move (`||` and `&&` keep their own rule)
  ["x.or.control", full("function f(a: number | undefined): string { return String((a || 0) + 1); }\n", "f", ["undefined", "4294967296"])],
  ["x.and.control", full('function f(a: string | undefined): string { return String(a && "ok"); }\n', "f", ["undefined", '"x"'])],
  ["x.orObject.control", full('interface O2 { s: string }\nfunction f(o: O2 | undefined): string { const w = o || { s: "d" }; return w.s; }\n', "f", ["undefined", '{ s: "q" }'])],
  ["x.andUnion.control", full("function f(b: boolean, v: number): string { const w = b && v; return String(w); }\n", "f", ["true, 4294967296", "false, 1"])],
  ["x.assign.noNarrow", full("function f(a: number | undefined): string { let x = a; x ??= 0; return String(x + 1); }\n", "f", ["undefined", "4294967296"])],
  ["x.lazyRight.sideEffect", full('let calls = 0;\nfunction bump(): number { calls++; return 7; }\nfunction f(a: number | undefined): string { const w = a ?? bump(); return w + ":" + calls; }\n', "f", ["undefined", "1"])],
  ["x.neverRight.fail", full("function f(a: number | undefined): string { const w = a ?? fail(); return String(w + 1); }\n", "f", ["4294967296"])],
  ["x.chain.add", full("function f(a: number | undefined, b: number | undefined): string { return String((a ?? b ?? 0) + 1); }\n", "f", ["undefined, undefined", "undefined, 4294967296", "4294967296, 1"])],
  ["x.declaredLiteral.assign", full('type M = "fast" | "slow";\nfunction f(x: M | undefined): string { const m: M = x ?? "fast"; return m; }\n', "f", ["undefined", '"slow"'])],
  ["x.declaredLiteral.argument", full('type M = "fast" | "slow";\nfunction use(m: M): string { return m; }\nfunction f(x: M | undefined): string { return use(x ?? "fast"); }\n', "f", ["undefined", '"slow"'])],
];

// ---- exhaustive families: every combination, kept when tsc accepts (and, for rejected ones, a bounded sample).
const F = (name) => FORMS.find((f) => f[0] === name);
const PO = (name) => POSITIONS.find((p) => p[0] === name);
const FAMILIES = [
  { name: "ifaceClass", lefts: ["shU", "sqU"], rights: ["newSq", "shv"], forms: ["nn", "cond", "swapped"], pos: ["const"],
    cons: ["kind", "area", "instanceof", "in", "show", "typeof"] },
  { name: "spread", lefts: ["optU"], rights: [], forms: ["nn", "cond"], pos: ["const", "iife"], cons: ["show"], custom: "spread" },
  { name: "methodLit", lefts: [], rights: [], forms: ["nn", "cond"], pos: ["const"], cons: [], custom: "methodLit" },
  { name: "int32", lefts: ["lenInt", "indexInt", "charInt", "mapGetInt"], rights: ["zero", "big", "bigint"], forms: ["nn", "chain", "assign"], pos: ["const", "arg"],
    cons: ["addBig", "add", "show", "cmp"] },
  { name: "wrongMember", lefts: ["arrU", "objU", "optU", "tupU"], rights: ["arrStrv", "objStrv", "arrX", "arr12", "objA"], forms: ["nn"], pos: ["const"],
    cons: ["show", "length", "map"] },
  { name: "unknown", lefts: ["unknown", "any"], rights: ["emptyArr", "str", "zero", "arrX"], forms: ["nn"], pos: ["const", "iife"],
    cons: ["isArray", "typeof", "show", "str", "add"] },
  { name: "collections", lefts: ["setU", "mapU"], rights: ["newSet", "newMap"], forms: ["nn", "cond"], pos: ["const"], cons: ["size", "addOne", "show"] },
];
// Families that need their own declarations: left/right/consumer sets defined here.
function customFamily(kind) {
  const out = [];
  if (kind === "spread") {
    const lefts = [L("cfgU", "Cfg | undefined", ["undefined", "mkCfg()"], { prop: "name" })];
    const rights = [R("spreadOnly", "{ ...DEF }"), R("spreadPlus", '{ ...DEF, name: "x" }'), R("plusSpread", '{ name: "x", ...DEF }'), R("spreadCall", "{ ...mkCfg() }"), R("def", "DEF"), R("full", '{ retries: 1, name: "f" }')];
    for (const l of lefts) for (const r of rights) for (const f of ["nn", "cond", "chain", "swapped"]) for (const p of ["const", "iife"]) for (const c of ["cfg", "show"]) out.push([l, r, F(f), PO(p), CONS[c], "spread"]);
  } else if (kind === "methodLit") {
    const lefts = [L("hdU", "Hd | undefined", ["undefined", '{ name: "q", run: (x: number) => "q" + x }'], { prop: "name" }), L("kcU", "Kc | undefined", ["undefined", "new Kc()"], { cls: "Kc", prop: "x" })];
    const rights = [R("arrowLit", '{ name: "d", run: (x: number) => "r" + x }'), R("methodShort", '{ name: "d", run(x: number) { return "r" + x; } }'), R("kcArrow", "{ x: 2, m: () => \"q\" }"), R("kcShort", '{ x: 2, m() { return "q"; } }'), R("newKc", "new Kc()", { cls: "Kc" })];
    CLASSPROP.Kc = "x";
    for (const l of lefts) for (const r of rights) for (const f of ["nn", "cond"]) for (const c of ["runM", "callM", "show", "in"]) out.push([l, r, F(f), PO("const"), CONS[c], "methodLit"]);
  }
  return out;
}

// ---- the main matrix: every (left, right, order) pair once.
function mainMatrix() {
  const pairs = [];
  let k = 0;
  const lefts = LEFTS.filter((l) => !l.int32);
  for (const l of lefts) for (const r of RIGHTS) {
    const form = FORMS[k % FORMS.length];
    const pos = POSITIONS[Math.floor(k / FORMS.length) % POSITIONS.length];
    pairs.push({ k, l, r, form, pos, fam: "main" });
    k++;
  }
  return pairs;
}

const opts = { strict: true, target: ts.ScriptTarget.ES2020, module: ts.ModuleKind.CommonJS, lib: ["lib.es2020.d.ts"], noEmit: true, types: [], skipLibCheck: true };
// Every program is checked in its own ts.Program: the verdict of a many-file program can depend on the other files
// (the order of type ids changes some inferred unions), so a batch would make the oracle unreproducible.
const host = ts.createCompilerHost(opts);
const libCache = new Map();
const baseGet = host.getSourceFile.bind(host);
host.getSourceFile = (name, lang, onError, shouldCreate) => {
  if (!/[\/]lib\.[^\/]*\.d\.ts$/.test(name)) return baseGet(name, lang, onError, shouldCreate);
  if (!libCache.has(name)) libCache.set(name, baseGet(name, lang, onError, shouldCreate));
  return libCache.get(name);
};
const isNumericish = (t) => (t.flags & (ts.TypeFlags.NumberLike | ts.TypeFlags.BigIntLike)) !== 0;
function check(c) {
  if (c.tsc !== undefined) return c.tsc;
  const name = "/rt135b/" + c.id + ".ts";
  const text = prelude + c.body;
  const sf = ts.createSourceFile(name, text, ts.ScriptTarget.ES2020, true);
  const h = Object.assign({}, host, {
    getSourceFile: (n, l, e, s) => (n === name ? sf : host.getSourceFile(n, l, e, s)),
    fileExists: (n) => n === name || host.fileExists(n),
    readFile: (n) => (n === name ? text : host.readFile(n)),
  });
  const prog = ts.createProgram([name], opts, h);
  const file = prog.getSourceFile(name);
  const diags = [...prog.getSyntacticDiagnostics(file), ...prog.getSemanticDiagnostics(file)];
  c.tsc = [...new Set(diags.map((d) => "TS" + d.code))].join(",");
  // Tags from the checker: the type of `w` and whether a use of `w` was narrowed to never (a typeof guard that cannot hold).
  const checker = prog.getTypeChecker();
  const tags = new Set(c.tags ?? []);
  for (const code of new Set(diags.map((d) => "TS" + d.code))) tags.add("tsc:" + code);
  let wDecl = null, neverUse = false;
  (function visit(n) {
    if (ts.isVariableDeclaration(n) && ts.isIdentifier(n.name) && n.name.text === "w" && !wDecl) wDecl = n;
    if (ts.isIdentifier(n) && n.text === "w" && n.parent && !ts.isVariableDeclaration(n.parent)) {
      const t = checker.getTypeAtLocation(n);
      if (t.flags & ts.TypeFlags.Never) neverUse = true;
    }
    ts.forEachChild(n, visit);
  })(file);
  if (neverUse) tags.add("neverUse");
  if (wDecl) {
    const t = checker.getTypeAtLocation(wDecl.name);
    const members = t.isUnion() ? t.types : [t];
    if (t.flags & ts.TypeFlags.Any) tags.add("wAny");
    if (t.flags & ts.TypeFlags.Unknown) tags.add("wUnknown");
    if (t.isUnion()) tags.add("wUnion");
    if (t.isUnion() && members.length >= 2 && members.every(isNumericish)) tags.add("numericUnion");
    if (members.some((m) => m.flags & ts.TypeFlags.Object)) tags.add("objectValue");
    if (members.some((m) => m.flags & ts.TypeFlags.StringLike)) tags.add("stringMember");
    if (members.some((m) => m.flags & ts.TypeFlags.Undefined)) tags.add("undefMember");
    if (members.length >= 2 && members.every((m) => m.flags & (ts.TypeFlags.Object | ts.TypeFlags.Undefined | ts.TypeFlags.Null))) tags.add("objectUnion");
  }
  c.tags = [...tags].sort();
  return c.tsc;
}

const chosen = [];
// Tags of the curated programs that are documented limits (the known-limits table claims them by tag, not by id).
const CURATED_TAGS = {
  "x.int32Length.addBig": ["int32Left"], "x.int32Index.addBig": ["int32Left"],
  "x.ifaceInstanceof.narrow": ["ifaceInstanceof"], "x.ifaceInstanceof.conditional": ["ifaceInstanceof"], "x.ifaceIn.narrow": ["ifaceIn"],
  "x.wrongMember.array": ["wrongMember"], "x.wrongMember.object": ["wrongMember"],
  "x.unknownArray.isArray": ["unknownIsArray"], "x.unknownLeft.toString": ["unknownMember"],
  "x.setUnrelated.size": ["collectionArgs"], "x.setAnyAbsorbed.add": ["collectionArgs"],
  "x.assign.noNarrow": ["assignNoNarrow"], "x.arrDiffElem.join": ["arrayUnionMember"], "x.methodLiteral.classTarget": ["methodLiteral"],
  "x.methodLiteral.plus": ["methodLiteral"], "x.methodLiteral.times": ["methodLiteral"], "x.methodLiteral.compare": ["methodLiteral"], "x.methodLiteral.walkPlus": ["methodLiteral"],
  "x.genericBody.restTruthy": ["genericBodyTruthy"], "x.int64Wrap.map": ["int32Left"], "x.unknownLeft.isArrayString": ["unknownIsArray"], "x.defaultParam.nullish": ["defaultParam"],
  "x.typeofParam.litAdd": ["literalParamArith"], "x.typeofParam.litMul": ["literalParamArith"],
};
for (const [id, body] of EXTRA) { const c = { id, body, tsc: undefined, tags: ["curated", ...(CURATED_TAGS[id] ?? [])] }; check(c); chosen.push(c); }

function build(l, r, form, pos, cons, fam, order) {
  const body = program(l, r, form, pos, cons, "");
  const tags = [`fam:${fam}`, `l:${l.name}`, `r:${r.name}`, `f:${form[0]}`, `p:${pos[0]}`, `c:${cons[0]}`];
  if (l.int32) tags.push("int32Left");
  // An interface (or the class that implements it) joined with the implementing class: instanceof / in lose the class (RT-146/147).
  const ifacePair = ["shU", "sqU"].includes(l.name) || ["newSq", "shv"].includes(r.name);
  if (ifacePair && cons[0] === "instanceof") tags.push("ifaceInstanceof");
  if (ifacePair && cons[0] === "in") tags.push("ifaceIn");
  if (l.type === "any" || r.name === "anyv") tags.push("anyOperand");
  return { id: `${fam}.${l.name}.${r.name}.${form[0]}.${pos[0]}.${cons[0]}`, body, tsc: undefined, tags };
}
const seen = new Set(chosen.map((c) => c.id));
const push = (c) => { if (!seen.has(c.id)) { seen.add(c.id); chosen.push(c); } };

// Exhaustive families.
for (const fam of FAMILIES) {
  if (fam.custom) {
    for (const [l, r, form, pos, cons, name] of customFamily(fam.custom)) { const c = build(l, r, form, pos, cons, name); check(c); push(c); }
    continue;
  }
  let rejectedKept = 0;
  for (const ln of fam.lefts) for (const rn of fam.rights) for (const fn of fam.forms) for (const pn of fam.pos) for (const cn of fam.cons) {
    const c = build(LEFT[ln], RIGHT[rn], F(fn), PO(pn), CONS[cn], fam.name);
    check(c);
    if (!c.tsc) push(c);
    else if (rejectedKept < 40 && (rejectedKept++ % 4 === 0)) push(c);
  }
}

// Generic body: a declared type parameter on the right, crossed with typeof / instanceof consumers.
{
  const lefts = [["numU", "number | undefined", ["undefined", "5", "4294967296"]], ["strU", "string | undefined", ["undefined", '"x"']], ["clsU", "P | undefined", ["undefined", "new P()"]],
    ["strNumU", "string | number | undefined", ["undefined", '"z"', "5"]]];
  const targs = [["string", '"abc"'], ["number", "7"], ["P", "new Q()"]];
  const ops = [["nn", "a ?? d"], ["cond", "c ? a : d"]];
  const cons = [
    ["typeofNum", 'return typeof w === "number" ? String(w + 1) : "-1";'],
    ["typeofLabel", 'return typeof w === "number" ? "n" : typeof w === "string" ? "s" : "other";'],
    ["typeofStr", 'return typeof w === "string" ? w.toUpperCase() : "nonstr";'],
    ["instanceofP", 'return w instanceof P ? "P" + w.p : "nonP";'],
    ["show", "return show(w);"],
  ];
  for (const [ln, lt, lv] of lefts) for (const [tn, tv] of targs) for (const [on, oe] of ops) for (const [cn, ce] of cons) {
    const calls = lv.flatMap((v) => [`r<${tn}>(${v}, ${tv}, true)`, `r<${tn}>(${v}, ${tv}, false)`]).join(", ");
    const body = `function f<T>(a: ${lt}, d: T, c: boolean): string { const w = ${oe}; ${ce} }
function r<T>(a: ${lt}, d: T, c: boolean): string { try { return f<T>(a, d, c); } catch (e) { return "throw"; } }
export function main(): string { return [${calls}].join("|"); }
`;
    const c = { id: `genericBody.${ln}.${tn}.${on}.${cn}`, body, tsc: undefined, tags: ["fam:genericBody", "genericBody", `l:${ln}`, `f:${on}`, `c:${cn}`] };
    check(c);
    if (!c.tsc) push(c); else if ((chosen.length % 3) === 0) push(c);
  }
}

// The main matrix.
for (const p of mainMatrix()) {
  const list = CONSUMERS.map((cons) => build(p.l, p.r, p.form, p.pos, cons, "main"));
  const rot = (from) => list.map((_, i) => list[(from + i) % list.length]);
  const start = p.k % list.length;
  let acc = null;
  for (const c of rot(start)) { check(c); if (!c.tsc) { acc = c; break; } }
  if (acc) push(acc);
  if (!acc || p.k % 3 === 0) {
    for (const c of rot(start + 7)) { check(c); if (c.tsc) { push(c); break; } }
  }
}
// The swapped order: the right operand typed like a left (`R' ?? L'`), as `(c ? R : undefined) ?? L`, for every pair.
for (const l of LEFTS.filter((x) => !x.int32)) for (const r of RIGHTS) {
  const form = F("swapped");
  const pos = POSITIONS[(l.name.length + r.name.length) % POSITIONS.length];
  const list = CONSUMERS.map((cons) => build(l, r, form, pos, cons, "swap"));
  const start = (l.name.length * 7 + r.name.length) % list.length;
  for (let i = 0; i < list.length; i++) { const c = list[(start + i) % list.length]; check(c); if (!c.tsc) { push(c); break; } }
}

chosen.sort((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));
const lines = [JSON.stringify({ header: true, typescript: ts.version, node: process.version, generator: "generate.js", prelude })];
for (const c of chosen) {
  let node = "";
  if (!c.tsc) {
    const js = ts.transpileModule(prelude + c.body, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2020 } }).outputText;
    node = vm.runInContext(js + "\nexports.main()", vm.createContext({ exports: {} }), { timeout: 2000 });
  }
  lines.push(JSON.stringify({ id: c.id, body: c.body, tsc: c.tsc, node, tags: c.tags }));
}
fs.writeFileSync(out, lines.join("\n") + "\n");
console.log("programs", chosen.length, "tsc-accepted", chosen.filter((c) => !c.tsc).length, "typescript", ts.version, "node", process.version);
