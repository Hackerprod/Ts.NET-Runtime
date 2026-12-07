// Generator of cases.jsonl, the oracle fixture of RT-135a (differential test of the type of `c ? a : b`).
// Usage: node generate.js [outFile]
// Needs the `typescript` package (5.9.3) and node; point TSDIR at the package directory when it is not
// resolvable from here. The xUnit test only reads cases.jsonl, it needs neither node nor tsc.
// Line 1 of the output is the header (tool versions and the shared prelude); each other line is one program:
// {"id", "body", "tsc": "" when tsc 5.9.3 --strict accepts it or the diagnostic codes, "node": the output of main()}.
// The program is prelude + body. Selection is deterministic: the curated programs (EXTRA), then every ordered pair of
// branch types once, with a position and a consumer chosen by rotation among the consumers tsc accepts, and a third of
// the pairs also with a consumer tsc rejects.
"use strict";
const fs = require("fs"), path = require("path"), vm = require("vm");
const ts = require(process.env.TSDIR || "typescript");
const out = process.argv[2] || path.join(__dirname, "cases.jsonl");

const prelude = `class SA { a = 1; }
class SB { b = "q"; }
class Bs { n = 3; }
class Dv extends Bs { m = 4; }
function bigN(): number { return 4294967296; }
function strv(): string { return "ab"; }
function unk(): unknown { return 7; }
function anyv(): any { return 3; }
function fail(): never { throw new Error("x"); }
function pass<T>(x: T): T { return x; }
function lit(): "a" | "b" { return "a"; }
function lu(): 2 | 3 { return 3; }
function pairv(): [number, string] { return [1, "t"]; }
function nu(): number | undefined { return undefined; }
function s0(): string { return ""; }
function must<T>(v: T | null): T { if (v === null) throw new Error("null"); return v; }
function mu<T>(v: T | undefined): T { if (v === undefined) throw new Error("undefined"); return v; }
function wrap<T>(a: { v: T }): T { return a.v; }
function run<T>(f: () => T): T { return f(); }
function decs(): string | null { return "ab"; }
function decnu(): number | undefined { return 7; }
interface OptA { a: number; b?: number }
interface ShA { kind: string; area(): number }
class SqA implements ShA { kind = "sq"; area(): number { return 4; } }
interface RwA { a: number }
class PtD { x = 1; y = 2; }
class BoxG<T> { constructor(public v: T) {} get(): T { return this.v; } }
function show(x: unknown): string {
  return typeof x === "string" ? "s:" + x : typeof x === "number" ? "n:" + x : typeof x === "bigint" ? "b:" + x :
    typeof x === "boolean" ? "t:" + x : x === null ? "null" : x === undefined ? "undef" : Array.isArray(x) ? "arr" :
    typeof x === "function" ? "fn" : "obj";
}
`;

// Branch types: [name, expression, declared type of the expression].
const K = [
  ["intLit", "0", "number"], ["floatLit", "1.5", "number"], ["numVar", "bigN()", "number"], ["bigint", "5n", "bigint"],
  ["strVar", "strv()", "string"], ["strLit", '"q"', "string"], ["boolLit", "true", "boolean"], ["nullLit", "null", "null"],
  ["undef", "undefined", "undefined"], ["neverCall", "fail()", "never"], ["unknown", "unk()", "unknown"], ["any", "anyv()", "any"],
  ["objX", "{ x: 1 }", "{ x: number }"], ["objY", '{ y: "s" }', "{ y: string }"], ["objN0", "{ n: 0 }", "{ n: number }"],
  ["objNBig", "{ n: bigN() }", "{ n: number }"], ["sibA", "new SA()", "SA"], ["sibB", "new SB()", "SB"], ["derived", "new Dv()", "Dv"],
  ["base", "new Bs()", "Bs"], ["arrNum", "[1, 2]", "number[]"], ["arrStr", '["a"]', "string[]"], ["tuple", "pairv()", "[number, string]"],
  ["fnA", "(x: number) => 5", "(x: number) => number"], ["fnB", "(x: number) => x + 1", "(x: number) => number"], ["litUnion", "lit()", '"a" | "b"'],
  ["numLitUnion", "lu()", "2 | 3"], ["genNum", "pass(bigN())", "number"], ["genStr", 'pass("g")', "string"],
  ["genNull", "must(decs())", "string"], ["genUndef", "mu(decnu())", "number"], ["genObj", 'wrap({ v: "w" })', "string"], ["genFn", 'run(() => "r")', "string"],
];
// Positions: [name, (a, b, ta, tb) => { top: top-level declarations, stmt: statements defining `w`, direct: statements that return }].
const P = [
  ["const", (a, b) => ({ stmt: `const w = c ? ${a} : ${b};` })],
  ["arg", (a, b) => ({ stmt: `const w = pass(c ? ${a} : ${b});` })],
  ["ret", (a, b, ta, tb) => ({ top: `function g(c: boolean): ${ta} | ${tb} { return c ? ${a} : ${b}; }\n`, stmt: `const w = g(c);` })],
  ["retInferred", (a, b) => ({ top: `function g(c: boolean) { return c ? ${a} : ${b}; }\n`, stmt: `const w = g(c);` })],
  ["prop", (a, b) => ({ stmt: `const w = { k: c ? ${a} : ${b} }.k;` })],
  ["concat", (a, b) => ({ direct: `return show("k" + (c ? ${a} : ${b}));` })],
  ["tmpl", (a, b) => ({ direct: "return show(`<${c ? " + a + " : " + b + "}>`);" })],
  ["nested", (a, b) => ({ stmt: `const w = c ? (d ? ${a} : ${b}) : ${b};` })],
  ["and", (a, b) => ({ stmt: `const w = d && (c ? ${a} : ${b});` })],
  ["or", (a, b) => ({ stmt: `const w = s0() || (c ? ${a} : ${b});` })],
  ["nullish", (a, b) => ({ stmt: `const w = nu() ?? (c ? ${a} : ${b});` })],
];
// Consumers of `w`; the `in` and `instanceof` guards name a property and a class that one of the two branches has.
const PROP = { objX: "x", objY: "y", objN0: "n", objNBig: "n", sibA: "a", sibB: "b", base: "n", derived: "n" };
const CLASS = { sibA: "SA", sibB: "SB", derived: "Dv", base: "Bs" };
const pick = (table, an, bn, dflt) => table[an] ?? table[bn] ?? dflt;
const C = [
  ["add", () => "return show(w + 1);"], ["mul", () => "return show(w * 2);"], ["length", () => "return show(w.length);"],
  ["typeof", () => 'return typeof w === "number" ? show(w + 1) : typeof w === "string" ? show(w.length) : show(w);'],
  ["in", (an, bn) => { const p = pick(PROP, an, bn, "x"); return `return "${p}" in w ? show(w.${p}) : show(w);`; }],
  ["instanceof", (an, bn) => { const k = pick(CLASS, an, bn, "SA"); const p = k === "SA" ? "a" : k === "SB" ? "b" : "n"; return `return w instanceof ${k} ? show(w.${p}) : show(w);`; }],
  ["forof", () => "let n = 0; for (const x of w) { n++; } return show(n);"], ["index", () => "return show(w[0]);"],
  ["call", () => "return typeof w === \"function\" ? show(w(1)) : show(w);"],
];

function program(a, b, ta, tb, pos, cons, an, bn) {
  const p = pos[1](a, b, ta, tb);
  const body = p.direct ?? `${p.stmt} ${cons[1](an, bn)}`;
  const calls = [["true", "true"], ["true", "false"], ["false", "true"], ["false", "false"]]
    .map(([c, d]) => `r(${c}, ${d})`).join(", ");
  return `${p.top ?? ""}function f(c: boolean, d: boolean): string { ${body} }
function r(c: boolean, d: boolean): string { try { return f(c, d); } catch (e) { return "throw"; } }
export function main(): string { return [${calls}].join("|"); }
`;
}

// Curated programs for the shapes reported by SKYNET and the known limit of object literal widths.
const wrap = (top, body) => `${top}function f(c: boolean, d: boolean): string { ${body} }
function r(c: boolean, d: boolean): string { try { return f(c, d); } catch (e) { return "throw"; } }
export function main(): string { return [r(true, true), r(true, false), r(false, true), r(false, false)].join("|"); }
`;
const EXTRA = [
  ["x.intNum.add", "const w = c ? 0 : bigN(); return show(w + 1);"],
  ["x.intNum.mul", "const w = c ? 0 : bigN(); return show(w * 2);"],
  ["x.numInt.add", "const w = c ? bigN() : 0; return show(w + 1);"],
  ["x.intFloat.mul", "const w = c ? 0 : 1.5; return show(w * 2);"],
  ["x.intPi.mul", "const w = c ? 0 : Math.PI; return show(w * 2);"],
  ["x.intParseFloat.mul", 'const w = c ? 0 : parseFloat("2.5"); return show(w * 2);'],
  ["x.numStr.typeofNumber", 'const w = c ? bigN() : strv(); return typeof w === "number" ? show(w + 1) : show(w.length);'],
  ["x.strNum.typeofNumber", 'const w = c ? strv() : bigN(); return typeof w === "number" ? show(w + 1) : show(w.length);'],
  ["x.litStr.typeofString", 'const w = c ? 1 : "ab"; return typeof w === "string" ? show(w.length) : show(w + 1);'],
  ["x.litStr.addRejected", 'const w = c ? 1 : "ab"; return show(w + 1);'],
  ["x.sameLiteral.compare", "const w = c ? 1 : 0; return show(w < 1);"],
  ["x.objects.in", 'const o: { x: number } = { x: 1 }; const p: { y: string } = { y: "s" }; const w = c ? o : p; return "x" in w ? show(w.x + 1) : show(w.y);'],
  ["x.siblings.instanceof", "const w = c ? new SA() : new SB(); return w instanceof SA ? show(w.a) : show(w.b);"],
  ["x.objectLiteralWidth.add", "const w = c ? { n: 0 } : { n: bigN() }; return show(w.n + 1);"],
  ["x.nested.join", "const w = c ? (d ? 0 : bigN()) : 1.5; return show(w * 2);"],
  ["x.mustShape.endsWith", 'const raw = c ? "" : must(decs()); return show(raw.endsWith("b"));'],
  ["x.mustShape.add", "const w = c ? 0 : must(nu() ?? 4294967296); return show(w + 1);"],
  ["x.mustUndefined.add", "const w = c ? 0 : mu(decnu()); return show(w + 1);"],
  ["x.wrapShape.length", 'const w = c ? "" : wrap({ v: "ab" }); return show(w.length);'],
  ["x.runShape.endsWith", 'const w = c ? "" : run(() => "ab"); return show(w.endsWith("b"));'],
  ["x.unresolvedT.assign", 'const w = run(() => "s"); const n: number = w; return show(n);'],
  ["x.mustUnresolved.assign", "const w = must(decs()); const n: number = w; return show(n);"],
  ["x.wrapUnresolved.assign", 'const w = wrap({ v: "s" }); const n: number = w; return show(n);'],
  ["x.bigintNumber.compare", "const w = c ? 5n : bigN(); return show(w > 1);"],
  ["x.intLiteralPair.add", "const w = c ? 2147483647 : 1; return show(w + 1);"],
  ["x.arrayLiteral.length", "const n = bigN(); const w = c ? 0 : n; const a = [1, 2, w]; return show(a.length);"],
  ["x.concat.join", 'return show("k" + (c ? bigN() : strv()));'],
  ["x.shapeArray.map", 'const arr: number[] = [1, 2, 3]; return show((c ? arr : [9]).map((x) => x * 2).join("-"));'],
  ["x.shapeArray.mapSwapped", 'const arr: number[] = [1, 2, 3]; return show((c ? [9] : arr).map((x) => x * 2).join("-"));'],
  ["x.shapeArray.float", 'const fl: number[] = [1.5]; return show((c ? fl : [9]).map((x) => x * 2).join("-"));'],
  ["x.shapeArray.forof", 'const arr: number[] = [bigN(), 2]; const w = c ? arr : [9]; let s = 0; for (const x of w) { s += x; } return show(s);'],
  ["x.shapeArray.join", 'const w = c ? [1, 2] : [bigN()]; return show(w.join("+"));'],
  ["x.shapeArray.nested", 'const m: number[][] = [[bigN()]]; const w = c ? m : [[1]]; return show(w[0][0] + 1);'],
  ["x.shapeObject.add", 'const o: { a: number } = { a: bigN() }; const w = c ? o : { a: 2 }; return show(w.a + 1);'],
  ["x.shapeObject.swapped", 'const o: { a: number } = { a: bigN() }; const w = c ? { a: 2 } : o; return show(w.a + 1);'],
  ["x.shapeObject.nested", 'const o: { a: { b: number } } = { a: { b: bigN() } }; const w = c ? o : { a: { b: 2 } }; return show(w.a.b + 1);'],
  ["x.strArray.isArray", 'const arr: number[] = [1]; const w = c ? strv() : arr; return show(Array.isArray(w) ? "A" : w.toUpperCase());'],
  ["x.optional.member", 'const o1: OptA = { a: 1 }; const w = c ? o1 : { a: 2 }; return show(w.b ?? 9);'],
  ["x.optional.swapped", 'const o1: OptA = { a: 1 }; const w = c ? { a: 2 } : o1; return show(w.b ?? 9);'],
  ["x.optional.width", 'const o1: OptA = { a: bigN() }; const w = c ? o1 : { a: 2 }; return show(w.a + 1);'],
  ["x.optional.array", 'const o1: OptA = { a: 1 }; const w = c ? [o1] : [{ a: 2 }]; return show(w.map((x) => x.a + (x.b ?? 0)).join("+"));'],
  ["x.classLiteral.width", 'const p = new PtD(); const w = c ? p : { x: bigN(), y: 1 }; return show(w.x + 1);'],
  ["x.arrayUnrelated.join", 'const w = c ? [1] : ["x"]; return show(w.join(","));'],
  ["x.arrayUnrelated.map", 'const s: string[] = ["x"]; const w = c ? s : [1]; return show(w.map((x) => String(x)).join("-"));'],
  ["x.arrayUnrelated.forof", 'const s: string[] = ["x"]; const w = c ? s : [1]; let t = ""; for (const x of w) { t += x; } return show(t);'],
  ["x.genericInstance.union", 'const b = new BoxG<number>(bigN()); const w = c ? b : new BoxG(1); return show(w.get() + 1);'],
  ["x.ifaceMethods.member", 'const sh: ShA = { kind: "q", area: () => 3 }; const w = c ? sh : new SqA(); return show(w.kind.toUpperCase());'],
  ["x.inNarrowing.absorbed", 'const rw: RwA = { a: bigN() }; const w = c ? { a: 1, b: 2 } : rw; return "b" in w ? show(w.b) : show(w.a);'],
  ["x.objectLiteralWidth.absorbedWrite", 'const x = { a: 1 }; const rw: RwA = { a: 2 }; const w = c ? x : rw; w.a = bigN(); return show(x.a + 1);'],
];

const cand = [];
let k = 0;
for (const [an, ae, at] of K) for (const [bn, be, bt] of K) {
  const pos = P[k % P.length];
  for (const cons of C) cand.push({ k, id: `${an}.${bn}.${pos[0]}.${cons[0]}`, body: program(ae, be, at, bt, pos, cons, an, bn), cons: cons[0] });
  k++;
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
function check(c) {
  if (c.tsc !== undefined) return c.tsc;
  const name = "/rt135a/" + c.id + ".ts";
  const text = prelude + c.body;
  const h = Object.assign({}, host, {
    getSourceFile: (n, l, e, s) => (n === name ? ts.createSourceFile(n, text, ts.ScriptTarget.ES2020) : host.getSourceFile(n, l, e, s)),
    fileExists: (n) => n === name || host.fileExists(n),
    readFile: (n) => (n === name ? text : host.readFile(n)),
  });
  const prog = ts.createProgram([name], opts, h);
  return (c.tsc = [...new Set(ts.getPreEmitDiagnostics(prog).map((d) => "TS" + d.code))].join(","));
}

const chosen = EXTRA.map(([id, body]) => ({ id, body: wrap("", body), tsc: undefined }));
for (const c of chosen) check(c);
const byPair = new Map();
for (const c of cand) { if (!byPair.has(c.k)) byPair.set(c.k, []); byPair.get(c.k).push(c); }
for (const [pk, list] of byPair) {
  const r = Math.floor(pk / P.length);
  const rotated = (from) => list.map((_, i) => list[(from + i) % list.length]);
  const acc = rotated(r).find((c) => !check(c));
  if (acc) chosen.push(acc);
  if (!acc || pk % 3 === 0) {
    const rej = rotated(r + 3).find((c) => check(c));
    if (rej) chosen.push(rej);
  }
}

const lines = [JSON.stringify({ header: true, typescript: ts.version, node: process.version, generator: "generate.js", prelude })];
for (const c of chosen) {
  let node = "";
  if (!c.tsc) {
    const js = ts.transpileModule(prelude + c.body, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2020 } }).outputText;
    node = vm.runInContext(js + "\nexports.main()", vm.createContext({ exports: {} }), { timeout: 2000 });
  }
  lines.push(JSON.stringify({ id: c.id, body: c.body, tsc: c.tsc, node }));
}
fs.writeFileSync(out, lines.join("\n") + "\n");
console.log("programs", chosen.length, "tsc-accepted", chosen.filter((c) => !c.tsc).length, "typescript", ts.version, "node", process.version);
