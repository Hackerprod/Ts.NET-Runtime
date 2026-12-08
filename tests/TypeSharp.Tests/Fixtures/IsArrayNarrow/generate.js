// Generator of cases.jsonl, the oracle fixture of RT-144 (differential test of `Array.isArray(x)` as a type guard).
// Usage: node generate.js [outFile]
// Needs the `typescript` package (5.9.3) and node; point TSDIR at the package directory when it is not resolvable from
// here. The xUnit test only reads cases.jsonl, it needs neither node nor tsc.
// Line 1 of the output is the header (tool versions and the shared prelude); each other line is one program:
// {"id", "body", "tsc": "" when tsc 5.9.3 --strict accepts it or the diagnostic codes, "node": the output of main(),
//  "tags": [...]}. The program is prelude + body. The tags are facts about the program (its axes) and answers of the tsc
// checker (the type handed to `Array.isArray`, whether a guard is written in an unusual form); known-limits.tsv claims
// disagreements by tag, never by the spelling of an id (except the curated `x.` rows).
// Selection is deterministic and has no randomness: the matrix (28 left types x 9 guard forms, plus the property and
// `this` paths of the 25 non-generic ones), three hand-written families of the RT-144 validation (assignments and
// closures, sequential narrowing, `for...of` over `any[]` and the any-arithmetic idioms of RT-77) and the curated rows
// (x.*). Ids are `<family>.<name>`: g matrix, p paths, h hand, c sequential, r77/r77i any arithmetic, s SKYNET idioms,
// fo for...of, x curated.
"use strict";
const fs = require("fs"), path = require("path"), vm = require("vm");
const ts = require(process.env.TSDIR || "typescript");
const out = process.argv[2] || path.join(__dirname, "cases.jsonl");

const progs = {}, tagsOf = {};
let cur = [];
const add = (id, src) => {
  if (progs[id]) throw new Error("dup " + id);
  if (!src.startsWith(PRE)) throw new Error("program without the prelude: " + id);
  progs[id] = src.slice(PRE.length); tagsOf[id] = cur; cur = [];
};

// shared prelude of every program
// Helpers build the arguments that the engine cannot yet type at a call site (an array literal or `new Set([..])` against a
// union parameter: RT-145, RT-156); they keep the programs about the guard. (An enum member is not usable as a value of its
// enum type either, so the `E | number[]` left type is not in the matrix; `enum E` stays for the hand-written programs.)
const PRE = `class Foo { n = 1; }
enum E { A, B }
function foos(): Foo[] { return [new Foo(), new Foo()]; }
function aSet(): Set<number> { const s = new Set<number>(); s.add(1); s.add(2); return s; }
function aMap(): Map<string, number> { const m = new Map<string, number>(); m.set("a", 1); return m; }
`;
// ---- generated matrix: left type x guard form
const specs=[
 {id:"unk",L:"unknown",vals:['[1,"a",4294967296]','"x"','5','null','undefined','({a:1})','new Set([1])','new Uint8Array(2)','(() => 1)','[]','[[1],[2,3]]'],T:'$.length + ":" + $.map((x) => String(x)).join(",")',F:'typeof $'},
 {id:"s_na",L:"string | number[]",vals:['"ab"','[1,2,4294967296]','[]'],T:'$.length + ":" + $.reduce((a, b) => a + b, 0)',F:'$.toUpperCase()'},
 {id:"sa_s_n",L:"string[] | string | null",vals:['["a","b"]','"cd"','null','[]'],T:'$.join("+")',F:'String($)'},
 {id:"na_u",L:"number[] | undefined",vals:['[1,2]','undefined','[]'],T:'String($.length)',F:'String($)'},
 {id:"na_sa",L:"number[] | string[]",vals:['[1,2]','["a"]'],T:'String($.length)',F:'String($)'},
 {id:"tt",L:"T | T[]",hdr:"function f<T>(v: T | T[]): string",call:(v)=>`f<number>(${v})`,vals:['5','[1,2]','[]'],T:'$.length + "/" + String($[0])',F:'String($)'},
 {id:"tt2",L:"T[] | T",hdr:"function f<T>(v: T[] | T): string",call:(v)=>`f<string>(${v})`,vals:['"s"','["a","b"]'],T:'$.length + "/" + String($[0])',F:'String($)'},
 {id:"ro",L:"readonly number[] | string",vals:['"ab"','[1,2]'],T:'String($.length)',F:'String($)'},
 {id:"tup",L:"[number, string] | string",vals:['"ab"','[1,"z"]'],T:'String($[0]) + $[1]',F:'$.toUpperCase()'},
 {id:"obj",L:"{ a: number } | number[]",vals:['{a:1}','[1,2]'],T:'String($.length)',F:'String($.a)'},
 {id:"lenobj",L:"{ length: number } | number[]",vals:['{length:4}','[1,2]'],T:'String($.length)',F:'String($.length)'},
 {id:"set",L:"Set<number> | number[]",vals:['aSet()','[3]'],T:'String($.length)',F:'String($.size)'},
 {id:"map",L:"Map<string, number> | number[]",vals:['aMap()','[3,4]'],T:'String($.length)',F:'String($.size)'},
 {id:"fn",L:"(() => number) | number[]",vals:['(() => 7)','[1]'],T:'String($.length)',F:'String($())'},
 {id:"u8",L:"Uint8Array | number[]",vals:['new Uint8Array(3)','[1,2]'],T:'String($.length)',F:'String($.byteLength)'},
 {id:"rec",L:"Record<string, number> | number[]",vals:['{x:1}','[1]'],T:'String($.length)',F:'String(Object.keys($).length)'},
 {id:"big",L:"bigint | bigint[]",vals:['5n','[1n,2n]'],T:'String($.length)',F:'String($)'},
 {id:"dead",L:"string | number",vals:['"a"','5'],T:'String($.length)',F:'String($)'},
 {id:"any",L:"any",vals:['[1,2]','"s"','5','null'],T:'$.length + ":" + $.map((x: any) => String(x)).join(",")',F:'typeof $'},
 {id:"bool",L:"boolean | number[]",vals:['true','[1]'],T:'String($.length)',F:'String($)'},
 {id:"nn",L:"number[][] | null",vals:['[[1,2]]','null'],T:'String($[0].length)',F:'String($)'},
 {id:"n_na_sa",L:"number | number[] | string[]",vals:['5','[1]','["a","b"]'],T:'String($.length)',F:'String($ + 1)'},
 {id:"foo",L:"Foo | Foo[]",vals:['new Foo()','foos()'],T:'String($.length)',F:'String($.n)'},
 {id:"optobj",L:"{ a?: number } | number[]",vals:['{a:2}','{}','[1]'],T:'String($.length)',F:'String($.a)'},
 {id:"objobj",L:"object | number[]",vals:['{}','[1,2]'],T:'String($.length)',F:'typeof $'},
 {id:"recany",L:"Record<string, any> | number[]",vals:['{x:1}','[1]'],T:'String($.length)',F:'String(Object.keys($).length)'},
 {id:"s_sa",L:"string | string[]",vals:['" a "','["x","y"]'],T:'$.join()',F:'$.trim()'},
];
const forms={
 cond:(S,T,F)=>`return Array.isArray(${S}) ? ${T} : ${F};`,
 ifelse:(S,T,F)=>`if (Array.isArray(${S})) { return ${T}; } else { return ${F}; }`,
 early:(S,T,F)=>`if (!Array.isArray(${S})) { return ${F}; } return ${T};`,
 and:(S,T,F)=>`return String(Array.isArray(${S}) && (${T}).length > 1);`,
 oror:(S,T,F)=>`return String(!Array.isArray(${S}) || (${T}).length > 1);`,
 sw:(S,T,F)=>`switch (true) { case Array.isArray(${S}): return ${T}; default: return ${F}; }`,
 eq:(S,T,F)=>`return Array.isArray(${S}) === true ? ${T} : ${F};`,
 clos:(S,T,F)=>`if (Array.isArray(${S})) { const g = () => ${T}; return g(); } return ${F};`,
 notcond:(S,T,F)=>`return !Array.isArray(${S}) ? ${F} : ${T};`,
};
const sub=(s,S)=>s.split("$").join(S);
for(const sp of specs){
  for(const [fid,fm] of Object.entries(forms)){
    const hdr=sp.hdr||`function f(v: ${sp.L}): string`;
    const call=sp.call||((v)=>`f(${v})`);
    const body=fm("v",sub(sp.T,"v"),sub(sp.F,"v"));
    const calls=sp.vals.map(v=>call(v)).join(",\n    ");
    cur=["l:"+sp.id,"form:"+fid];
    add(`g_${sp.id}_${fid}`,`${PRE}${hdr} {\n  ${body}\n}\nexport function main(): string {\n  return [\n    ${calls}\n  ].join("|");\n}\n`);
  }
}
// path forms for a handful of specs: o.v, this.v
for(const sp of specs.filter(s=>!s.hdr)){
  const T=sub(sp.T,"o.v"),F=sub(sp.F,"o.v");
  const calls=sp.vals.map(v=>`f(${v})`).join(",\n    ");
  cur=["l:"+sp.id,"form:prop"];
  add(`p_${sp.id}_prop`,`${PRE}function f(x: ${sp.L}): string {\n  const o: { v: ${sp.L} } = { v: x };\n  return Array.isArray(o.v) ? ${T} : ${F};\n}\nexport function main(): string {\n  return [\n    ${calls}\n  ].join("|");\n}\n`);
  const T2=sub(sp.T,"this.v"),F2=sub(sp.F,"this.v");
  cur=["l:"+sp.id,"form:this"];
  add(`p_${sp.id}_this`,`${PRE}class H {\n  v: ${sp.L};\n  constructor(v: ${sp.L}) { this.v = v; }\n  run(): string { return Array.isArray(this.v) ? ${T2} : ${F2}; }\n}\nexport function main(): string {\n  return [\n    ${sp.vals.map(v=>`new H(${v}).run()`).join(",\n    ")}\n  ].join("|");\n}\n`);
}

// ---- the three hand-written families of the validation
const hand = [
(function({add,PRE}){
const M=(body)=>`${PRE}${body}`;
add("h_assign_in_true",M(`function f(v: unknown): string { if (Array.isArray(v)) { const n = v.length; v = 5; return String(n) + typeof v; } return "no"; }
export function main(): string { return [f([1,2]), f("s")].join("|"); }`));
add("h_assign_then_use",M(`function f(v: unknown): string { if (Array.isArray(v)) { v = 5; return String(v.length); } return "no"; }
export function main(): string { return f([1]); }`));
add("h_assign_array_back",M(`function f(v: unknown): string { v = [1,2,3]; if (Array.isArray(v)) { return String(v.length); } return "no"; }
export function main(): string { return f(1); }`));
add("h_let_assign_narrow",M(`function f(): string { let v: unknown = 5; v = [1,2]; return Array.isArray(v) ? String(v.length) : "x"; }
export function main(): string { return f(); }`));
add("h_while_chain",M(`function depth(x: unknown): number { let cur: unknown = x; let d = 0; while (Array.isArray(cur)) { d++; cur = cur[0]; } return d; }
export function main(): string { return [depth([[[1]]]), depth(1), depth([])].join("|"); }`));
add("h_while_chain2",M(`function leaf(x: unknown): string { let cur: unknown = x; while (Array.isArray(cur) && cur.length > 0) { cur = cur[0]; } return String(cur); }
export function main(): string { return [leaf([[["z"]]]), leaf("q"), leaf([[], 1])].join("|"); }`));
add("h_for_loop_body",M(`function f(xs: unknown[]): string { let n = 0; for (let i = 0; i < xs.length; i++) { const x = xs[i]; if (Array.isArray(x)) { n += x.length; } } return String(n); }
export function main(): string { return f([[1,2],3,[4],"ab",[]]); }`));
add("h_closure_let_later_assign",M(`function f(): string { let v: unknown = [1,2]; if (Array.isArray(v)) { const g = () => v.length; v = 3; return String(g()); } return "n"; }
export function main(): string { return f(); }`));
add("h_closure_let_noassign",M(`function f(): string { let v: unknown = [1,2]; if (Array.isArray(v)) { const g = () => v.length; return String(g()); } return "n"; }
export function main(): string { return f(); }`));
add("h_closure_const",M(`function f(u: unknown): string { const v = u; if (Array.isArray(v)) { return [1,2].map(() => v.length).join(","); } return "n"; }
export function main(): string { return [f([1,2,3]), f(1)].join("|"); }`));
add("h_closure_param_reassigned",M(`function f(v: unknown): string { if (v === undefined) { v = [1]; } if (Array.isArray(v)) { return [0].map(() => v.length).join(","); } return "n"; }
export function main(): string { return [f(undefined), f([1,2])].join("|"); }`));
add("h_elem_access",M(`function f(a: unknown[]): string { return Array.isArray(a[0]) ? String(a[0].length) : "no"; }
export function main(): string { return [f([[1,2]]), f([1])].join("|"); }`));
add("h_elem_access_const_idx",M(`function f(a: unknown[]): string { const first = a[0]; return Array.isArray(first) ? String(first.length) : "no"; }
export function main(): string { return [f([[1,2]]), f([1]), f([])].join("|"); }`));
add("h_len_and",M(`function f(u: unknown): string { const r = Array.isArray(u) && u.length; return String(r); }
export function main(): string { return [f([1,2]), f([]), f(5)].join("|"); }`));
add("h_len_and_cmp",M(`function f(u: unknown): boolean { return Array.isArray(u) && u.length > 1; }
export function main(): string { return [f([1,2]), f([1]), f("ab")].join("|"); }`));
add("h_opt_chain_arg",M(`function f(o?: { items?: unknown }): string { return Array.isArray(o?.items) ? "arr" : "no"; }
export function main(): string { return [f({items:[1]}), f(undefined), f({})].join("|"); }`));
add("h_opt_chain_arg_len",M(`function f(o?: { items?: unknown }): string { const it = o?.items; return Array.isArray(it) ? String(it.length) : "no"; }
export function main(): string { return [f({items:[1,2]}), f(undefined), f({})].join("|"); }`));
add("h_shadow_const",M(`function f(v: unknown): string { const Array = { isArray: (x: unknown): boolean => true }; return Array.isArray(v) ? "t" : "f"; }
export function main(): string { return [f(1), f([1])].join("|"); }`));
add("h_shadow_const_len",M(`function f(v: unknown): string { const Array = { isArray: (x: unknown): boolean => true }; if (Array.isArray(v)) { return String(v.length); } return "f"; }
export function main(): string { return [f("abc"), f([1])].join("|"); }`));
add("h_shadow_class",M(`class Array { static isArray(x: unknown): boolean { return true; } }
function f(v: unknown): string { return Array.isArray(v) ? "t" : "f"; }
export function main(): string { return [f(1), f([1])].join("|"); }`));
add("h_shadow_param",M(`function f(Array: { isArray: (x: unknown) => boolean }, v: unknown): string { return Array.isArray(v) ? "t" : "f"; }
export function main(): string { return [f({isArray: () => true}, 1), f({isArray: () => false}, [1])].join("|"); }`));
add("h_shadow_param_len",M(`function f(Array: { isArray: (x: unknown) => boolean }, v: unknown): string { if (Array.isArray(v)) { return String(v.length); } return "f"; }
export function main(): string { return f({isArray: () => true}, "abc"); }`));
add("h_shadow_block",M(`function f(v: unknown): string { { const Array = { isArray: (x: unknown): boolean => false }; if (Array.isArray(v)) { return "inner"; } } return globalThis.Array.isArray(v) ? "outer-arr" : "outer-no"; }
export function main(): string { return [f(1), f([1])].join("|"); }`));
add("h_alias",M(`function f(v: unknown): string { const isArr = Array.isArray; return isArr(v) ? String((v as any[]).length) : "no"; }
export function main(): string { return [f([1,2]), f(1)].join("|"); }`));
add("h_alias_narrow",M(`const isArr = Array.isArray;
function f(v: unknown): string { return isArr(v) ? String(v.length) : "no"; }
export function main(): string { return [f([1,2]), f(1)].join("|"); }`));
add("h_filter_isarray",M(`export function main(): string { const xs: unknown[] = [[1],2,"a",[3,4]]; return String(xs.filter(Array.isArray).length); }`));
add("h_filter_isarray_map",M(`export function main(): string { const xs: unknown[] = [[1],2,"a",[3,4]]; return xs.filter(Array.isArray).map((a) => a.length).join(","); }`));
add("h_filter_lambda",M(`export function main(): string { const xs: unknown[] = [[1],2,"a",[3,4]]; return xs.filter((x) => Array.isArray(x)).length + ""; }`));
add("h_filter_guard_lambda",M(`export function main(): string { const xs: unknown[] = [[1],2,"a",[3,4]]; return xs.filter((x): x is unknown[] => Array.isArray(x)).map((a) => a.length).join(","); }`));
add("h_find_isarray",M(`export function main(): string { const xs: unknown[] = [1,[7,8],2]; const r = xs.find(Array.isArray); return String(r === undefined ? -1 : r.length); }`));
add("h_some_isarray",M(`export function main(): string { const xs: unknown[] = [1,[7,8],2]; return String(xs.some(Array.isArray)) + String(xs.every(Array.isArray)); }`));
add("h_arraylike",M(`function f(v: unknown): string { return Array.isArray(v) ? "arr" : "no"; }
export function main(): string { return [f({length: 2, 0: "a", 1: "b"}), f("ab"), f(new Uint8Array(2)), f(new Set([1])), f(new Map()), f(Object.keys({a:1})), f(Array.from("ab")), f("a,b".split(",")), f([[1]].flat()), f(new Array(3)), f(Array.of(1))].join("|"); }`));
add("h_arraylike_args",M(`function f(...rest: number[]): string { return Array.isArray(rest) ? String(rest.length) : "no"; }
export function main(): string { return f(1,2,3); }`));
add("h_class_extends_array",M(`class MyArr extends Array<number> {}
function f(v: unknown): string { return Array.isArray(v) ? "arr" : "no"; }
export function main(): string { const m = new MyArr(); m.push(1); return f(m) + f({}); }`));
add("h_unk_nullish_empty",M(`function f(u: unknown): string { const v = u ?? []; return Array.isArray(v) ? String(v.length) : String(v); }
export function main(): string { return [f(null), f(undefined), f([1,2]), f(5), f("s")].join("|"); }`));
add("h_unk_nullish_str",M(`function f(u: unknown): string { const v = u ?? "d"; return Array.isArray(v) ? String(v.length) : typeof v; }
export function main(): string { return [f(null), f([1,2]), f(5)].join("|"); }`));
add("h_unk_nullish_forof",M(`function f(u: unknown): number { let n = 0; for (const x of Array.isArray(u) ? u : []) { n++; } return n; }
export function main(): string { return [f(null), f([1,2,3]), f("s")].join("|"); }`));
add("h_json_parse",M(`function f(s: string): string { const v: unknown = JSON.parse(s); if (Array.isArray(v)) { return v.map((x) => typeof x).join(","); } return typeof v; }
export function main(): string { return [f("[1,\\"a\\",null,[1]]"), f("{\\"a\\":1}"), f("5")].join("|"); }`));
add("h_json_parse_any",M(`function f(s: string): string { const v = JSON.parse(s); if (Array.isArray(v)) { return String(v.length); } return "no"; }
export function main(): string { return [f("[1,2]"), f("5")].join("|"); }`));
add("h_record_unknown_val",M(`function f(r: Record<string, unknown>): string { const v = r["k"]; if (Array.isArray(v)) { return String(v.length); } return "no"; }
export function main(): string { return [f({k:[1,2,3]}), f({k:1}), f({})].join("|"); }`));
add("h_record_unknown_val_forof",M(`function f(r: Record<string, unknown>): string { const v = r["k"]; let t = ""; if (Array.isArray(v)) { for (const x of v) { t += typeof x; } } return t; }
export function main(): string { return [f({k:[1,"a",null]}), f({k:1})].join("|"); }`));
add("h_nested_guards",M(`function f(v: unknown): string { if (Array.isArray(v)) { const w = v[0]; if (Array.isArray(w)) { return String(w.length) + String(v.length); } return "inner-no"; } return "no"; }
export function main(): string { return [f([[1,2,3],4]), f([1]), f(1)].join("|"); }`));
add("h_typeof_then_isarray",M(`function f(v: unknown): string { if (typeof v === "object" && v !== null && Array.isArray(v)) { return String(v.length); } return typeof v; }
export function main(): string { return [f([1,2]), f({}), f(null), f(3)].join("|"); }`));
add("h_isarray_then_typeof",M(`function f(v: unknown): string { if (!Array.isArray(v) && typeof v === "string") { return v.toUpperCase(); } return Array.isArray(v) ? "arr" : "other"; }
export function main(): string { return [f("ab"), f([1]), f(4)].join("|"); }`));
add("h_else_unknown",M(`function f(v: unknown): string { if (Array.isArray(v)) { return "arr"; } else { return typeof v === "string" ? v : "other"; } }
export function main(): string { return [f("s"), f([1]), f(4)].join("|"); }`));
add("h_ternary_nested",M(`function f(v: unknown): string { return Array.isArray(v) ? (v.length > 1 ? "many" : "one") : "no"; }
export function main(): string { return [f([1,2]), f([1]), f(0)].join("|"); }`));
add("h_wrap_unknown",M(`function f(v: unknown): number { const a = Array.isArray(v) ? v : [v]; return a.length; }
export function main(): string { return [f([1,2,3]), f(5), f(null)].join("|"); }`));
add("h_wrap_array",M(`function toArr(v: unknown): unknown[] { return Array.isArray(v) ? v : [v]; }
export function main(): string { return [toArr(1).length, toArr([1,2]).length, toArr(null).length].join("|"); }`));
add("h_wrap_array_T",M(`function toArr<T>(v: T | T[]): T[] { return Array.isArray(v) ? v : [v]; }
export function main(): string { return [toArr<number>(1).length, toArr<number>([1,2]).length].join("|"); }`));
add("h_wrap_array_T_infer",M(`function toArr<T>(v: T | T[]): T[] { return Array.isArray(v) ? v : [v]; }
export function main(): string { return [toArr(1).length, toArr([1,2]).length].join("|"); }`));
add("h_bare_T",M(`function f<T>(v: T): string { return Array.isArray(v) ? String(v.length) : "no"; }
export function main(): string { return [f<number[]>([1,2]), f<number>(1)].join("|"); }`));
add("h_bare_T_return",M(`function f<T>(v: T): T { if (Array.isArray(v)) { return v; } return v; }
export function main(): string { return [f<number[]>([1,2]).length, f<number>(1)].join("|"); }`));
add("h_T_extends",M(`function f<T extends number | number[]>(v: T): string { return Array.isArray(v) ? "arr" : "num"; }
export function main(): string { return [f(1), f([1])].join("|"); }`));
add("h_ro_array_false",M(`function f(v: readonly number[] | string): string { if (Array.isArray(v)) { return "arr"; } return typeof v; }
export function main(): string { return [f([1]), f("s")].join("|"); }`));
add("h_ro_array_false_use",M(`function f(v: readonly number[] | string): string { if (!Array.isArray(v)) { return v.toUpperCase(); } return "arr"; }
export function main(): string { return [f([1]), f("s")].join("|"); }`));
add("h_ro_tuple_false_use",M(`function f(v: readonly [number, string] | string): string { if (!Array.isArray(v)) { return v.toUpperCase(); } return "arr"; }
export function main(): string { return [f([1,"a"]), f("s")].join("|"); }`));
add("h_dead_ret",M(`function f(w: string | number): string | number { return Array.isArray(w) ? w : 0; }
export function main(): string { return String(f("a")) + String(f(3)); }`));
add("h_dead_len",M(`function f(w: string | number): string { return Array.isArray(w) ? String(w.length) : "no"; }
export function main(): string { return f("abc") + f(3); }`));
add("h_dead_unreachable_else",M(`function f(w: number[]): string { return Array.isArray(w) ? "arr" : String(w); }
export function main(): string { return f([1]); }`));
add("h_always_arr_len",M(`function f(w: number[]): string { if (Array.isArray(w)) { return String(w.length); } return "x"; }
export function main(): string { return f([1,2]); }`));
add("h_tuple_only",M(`function f(w: [number, number] | null): string { if (Array.isArray(w)) { return String(w[0] + w[1]); } return "null"; }
export function main(): string { return [f([1,2]), f(null)].join("|"); }`));
add("h_tuple_big",M(`function f(w: [number, number] | number): string { if (Array.isArray(w)) { return String(w[0] * w[1]); } return String(w * 2); }
export function main(): string { return [f([65536,65536]), f(3000000000)].join("|"); }`));
add("h_literal_union",M(`function f(w: "a" | "b" | string[]): string { if (Array.isArray(w)) { return String(w.length); } return w; }
export function main(): string { return [f("a"), f(["x","y"])].join("|"); }`));
add("h_obj_with_method",M(`interface Lister { items(): number[]; }
function f(w: Lister | number[]): string { if (Array.isArray(w)) { return String(w.length); } return String(w.items().length); }
export function main(): string { return [f({ items: () => [1,2,3] }), f([1])].join("|"); }`));
add("h_interface_all_optional",M(`interface Opts { verbose?: boolean; }
function f(w: Opts | string[]): string { if (Array.isArray(w)) { return "arr" + w.length; } return String(w.verbose); }
export function main(): string { return [f({ verbose: true }), f(["a"]), f({})].join("|"); }`));
add("h_interface_with_length_prop",M(`interface HasLen { length: number; tag: string; }
function f(w: HasLen | string[]): string { if (Array.isArray(w)) { return "arr" + w.length; } return w.tag + w.length; }
export function main(): string { return [f({ length: 3, tag: "t" }), f(["a"])].join("|"); }`));
add("h_interface_push_member",M(`interface Sink { push(x: number): void; count: number; }
function f(w: Sink | number[]): string { if (Array.isArray(w)) { w.push(1); return "arr" + w.length; } w.push(2); return String(w.count); }
export function main(): string { let c = 0; return [f({ push: () => { c++; }, count: 5 }), f([9])].join("|") + c; }`));
add("h_class_with_array_members",M(`class Stack { length = 0; push(x: number) { this.length++; } }
function f(w: Stack | number[]): string { if (Array.isArray(w)) { return "arr"; } w.push(1); return String(w.length); }
export function main(): string { return [f(new Stack()), f([1])].join("|"); }`));
add("h_class_with_array_members_len",M(`class Stack { length = 0; push(x: number) { this.length++; } }
function f(w: Stack | number[]): string { if (Array.isArray(w)) { return "arr" + w.length; } return "stack" + w.length; }
export function main(): string { return [f(new Stack()), f([1,2])].join("|"); }`));
add("h_promise_union",M(`function f(w: Promise<number> | number[]): string { return Array.isArray(w) ? String(w.length) : "promise"; }
export function main(): string { return [f([1,2]), f(Promise.resolve(1))].join("|"); }`));
add("h_date_union",M(`function f(w: Date | number[]): string { return Array.isArray(w) ? String(w.length) : String(w.getTime()); }
export function main(): string { return [f([1,2]), f(new Date(5))].join("|"); }`));
add("h_regex_union",M(`function f(w: RegExp | string[]): string { return Array.isArray(w) ? String(w.length) : String(w.source); }
export function main(): string { return [f(["a"]), f(/ab/)].join("|"); }`));
add("h_error_union",M(`function f(w: Error | string[]): string { return Array.isArray(w) ? String(w.length) : w.message; }
export function main(): string { return [f(["a"]), f(new Error("boom"))].join("|"); }`));
add("h_symbol_union",M(`function f(w: symbol | string[]): string { return Array.isArray(w) ? String(w.length) : "sym"; }
export function main(): string { return [f(["a"]), f(Symbol("s"))].join("|"); }`));
add("h_null_only_arr",M(`function f(w: string[] | null | undefined): string { if (Array.isArray(w)) { return w.join(""); } return w === null ? "null" : "undef"; }
export function main(): string { return [f(["a","b"]), f(null), f(undefined)].join("|"); }`));
add("h_arr_of_arr_union",M(`function f(w: number[][] | number[]): string { return Array.isArray(w) ? String(w.length) : "no"; }
export function main(): string { return [f([[1],[2]]), f([1])].join("|"); }`));
add("h_any_arr_param",M(`function f(w: any[] | string): string { return Array.isArray(w) ? String(w.length) : w.toUpperCase(); }
export function main(): string { return [f([1,"a"]), f("s")].join("|"); }`));
add("h_unknown_arr_param",M(`function f(w: unknown[] | string): string { return Array.isArray(w) ? String(w.length) : w.toUpperCase(); }
export function main(): string { return [f([1,"a"]), f("s")].join("|"); }`));
add("h_unknown_arr_elem",M(`function f(w: unknown[] | string): string { if (Array.isArray(w)) { return w.map((x) => typeof x).join(","); } return w; }
export function main(): string { return f([1,"a",null]); }`));
}),
(function({add,PRE}){
const M=(body)=>`${PRE}${body}`;
const idioms=[
 ["sum_plus","let t = 0; for (const x of V) { t += x; } return String(t);","[1,2,4294967296]"],
 ["sum_i32","let t = 0; for (const x of V) { t += x; } return String(t);","[2147483647,1]"],
 ["or0","let t = \"\"; for (const x of V) { t += String(x | 0) + \",\"; } return t;","[4294967296,7,2147483648]"],
 ["mul","let t = \"\"; for (const x of V) { t += String(x * 4294967296) + \",\"; } return t;","[4294967296,2,0.5]"],
 ["mul_i32","let t = \"\"; for (const x of V) { t += String(x * 65536) + \",\"; } return t;","[65536,2,3]"],
 ["eq","let t = \"\"; for (const x of V) { t += String(x == 1) + \",\"; } return t;","[\"1\",1,true]"],
 ["seq","let t = \"\"; for (const x of V) { t += String(x === 1) + \",\"; } return t;","[\"1\",1,true]"],
 ["div","let t = \"\"; for (const x of V) { t += String(x / 2) + \",\"; } return t;","[1,4294967296,5]"],
 ["shr","let t = \"\"; for (const x of V) { t += String(x >>> 0) + \",\"; } return t;","[-1,4294967297,5]"],
 ["shl","let t = \"\"; for (const x of V) { t += String(x << 1) + \",\"; } return t;","[1073741824,4294967296]"],
 ["mod","let t = \"\"; for (const x of V) { t += String(x % 3) + \",\"; } return t;","[4294967297,5,-7]"],
 ["neg","let t = \"\"; for (const x of V) { t += String(-x) + \",\"; } return t;","[4294967296,0,5]"],
 ["pow","let t = \"\"; for (const x of V) { t += String(x ** 2) + \",\"; } return t;","[65536,3,4294967296]"],
 ["gt","let t = \"\"; for (const x of V) { t += String(x > 2147483647) + \",\"; } return t;","[2147483648,5,\"3000000000\"]"],
 ["concat","let t = \"\"; for (const x of V) { t += x + \"s,\"; } return t;","[1,\"a\",null]"],
 ["inc","let t = \"\"; for (const x of V) { t += String(x + 1) + \",\"; } return t;","[2147483647,4294967296,\"5\"]"],
 ["mix","let t = 0; for (const x of V) { t = t * 31 + x; } return String(t);","[1000003,1000033,1000037,1000039]"],
 ["mathmax","let t = 0; for (const x of V) { t = Math.max(t, x); } return String(t);","[3,4294967296,7]"],
 ["cmp_le","let t = \"\"; for (const x of V) { t += String(x <= 2147483647) + \",\"; } return t;","[2147483647,2147483648,-1]"],
 ["sub","let t = \"\"; for (const x of V) { t += String(x - 4294967296) + \",\"; } return t;","[4294967296,1,5]"],
 ["bitand","let t = \"\"; for (const x of V) { t += String(x & 255) + \",\"; } return t;","[4294967295,256,257]"],
 ["incr","let t = \"\"; for (let x of V) { x++; t += String(x) + \",\"; } return t;","[2147483647,4294967296]"],
];
for(const [id,body,vals] of idioms){
  const U=(v)=>body.split("V").join(v);
  add(`r77_${id}_guard_forof`,M(`function f(u: unknown): string { if (Array.isArray(u)) { ${U("u")} } return "n"; }\nexport function main(): string { return f(${vals}); }`));
  add(`r77_${id}_anyarr_forof`,M(`function f(v: any[]): string { ${U("v")} }\nexport function main(): string { return f(${vals}); }`));
  add(`r77_${id}_anyvar_forof`,M(`function f(v: any): string { ${U("v")} }\nexport function main(): string { return f(${vals}); }`));
}
const idx=[
 ["sum_plus","let t = 0; for (let i = 0; i < V.length; i++) { t += V[i]; } return String(t);","[1,2,4294967296]"],
 ["or0","let t = \"\"; for (let i = 0; i < V.length; i++) { t += String(V[i] | 0) + \",\"; } return t;","[4294967296,7,2147483648]"],
 ["mul","let t = \"\"; for (let i = 0; i < V.length; i++) { t += String(V[i] * 4294967296) + \",\"; } return t;","[4294967296,2,0.5]"],
 ["eq","let t = \"\"; for (let i = 0; i < V.length; i++) { t += String(V[i] == 1) + \",\"; } return t;","[\"1\",1,true]"],
 ["first_or","return String(V[0] | 0) + String(V.length);","[4294967296]"],
 ["reduce","return String(V.reduce((a: any, b: any) => a + b, 0));","[1,2,4294967296]"],
 ["map","return V.map((x: any) => x * 4294967296).join(\",\");","[4294967296,2]"],
 ["foreach","let t = 0; V.forEach((x: any) => { t += x | 0; }); return String(t);","[4294967296,5]"],
];
for(const [id,body,vals] of idx){
  const U=(v)=>body.split("V").join(v);
  add(`r77i_${id}_guard`,M(`function f(u: unknown): string { if (Array.isArray(u)) { ${U("u")} } return "n"; }\nexport function main(): string { return f(${vals}); }`));
  add(`r77i_${id}_anyarr`,M(`function f(v: any[]): string { ${U("v")} }\nexport function main(): string { return f(${vals}); }`));
  add(`r77i_${id}_cast`,M(`function f(u: unknown): string { if (Array.isArray(u)) { const v = u as unknown[]; ${U("v")} } return "n"; }\nexport function main(): string { return f(${vals}); }`));
}
add("s_idiom_total",M(`function total(raw: unknown): number { let t = 0; if (Array.isArray(raw)) { for (const x of raw) { t += x; } } return t; }
export function main(): string { return String(total([1,2,3])) + "|" + String(total("x")); }`));
add("s_idiom_total_num",M(`function total(raw: unknown): number { let t = 0; if (Array.isArray(raw)) { for (const x of raw) { if (typeof x === "number") { t += x; } } } return t; }
export function main(): string { return String(total([1,2,"a",3000000000])) + "|" + String(total("x")); }`));
add("s_idiom_len",M(`function len(raw: unknown): number { return Array.isArray(raw) ? raw.length : 0; }
export function main(): string { return [len([1,2]), len("abc"), len(null)].join("|"); }`));
add("s_idiom_first",M(`function first(raw: unknown): number { return Array.isArray(raw) ? (raw[0] | 0) : -1; }
export function main(): string { return [first([5]), first([4294967296]), first(1), first([])].join("|"); }`));
add("s_idiom_ids",M(`function ids(raw: unknown): number[] { const out: number[] = []; if (Array.isArray(raw)) { for (const item of raw) { if (typeof item === "number" && item > 0) { out.push(item); } } } return out; }
export function main(): string { return ids([1,-2,3,"x",4294967296]).join(","); }`));
add("s_idiom_strs",M(`function strs(raw: unknown): string[] { const out: string[] = []; if (Array.isArray(raw)) { for (const item of raw) { if (typeof item === "string" && item.length <= 3) { out.push(item); } } } return out; }
export function main(): string { return strs(["a","bcd","efgh",1]).join(","); }`));
add("s_idiom_objs",M(`function names(raw: unknown): string[] { const out: string[] = []; if (Array.isArray(raw)) { for (const o of raw) { out.push(o.name); } } return out; }
export function main(): string { return names([{name:"a"},{name:"b"}]).join(","); }`));
add("s_idiom_rows",M(`function rows(value: unknown): unknown[] | null { return Array.isArray(value) && value.length <= 3 ? value : null; }
export function main(): string { const a = rows([1,2]); const b = rows([1,2,3,4]); const c = rows(5); return [a === null ? "null" : a.length, b === null ? "null" : b.length, c === null ? "null" : c.length].join("|"); }`));
add("s_idiom_every",M(`function allNum(raw: unknown): boolean { return Array.isArray(raw) && raw.every((x) => typeof x === "number"); }
export function main(): string { return [allNum([1,2]), allNum([1,"a"]), allNum(1)].join("|"); }`));
add("s_idiom_join",M(`function j(raw: unknown): string { return Array.isArray(raw) ? raw.join("-") : String(raw); }
export function main(): string { return [j([1,2,3]), j("s"), j(4294967296)].join("|"); }`));
add("s_idiom_push_any",M(`function f(raw: unknown): string { if (Array.isArray(raw)) { raw.push("z"); raw.push(4294967296); return raw.join(","); } return "n"; }
export function main(): string { return f([1]); }`));
add("s_idiom_push_typed",M(`function f(raw: unknown): string { if (Array.isArray(raw)) { raw.push("z"); return String(raw.length); } return "n"; }
export function main(): string { const a: number[] = [1]; const r = f(a); return r + a.join(","); }`));
add("s_idiom_set_idx",M(`function f(raw: unknown): string { if (Array.isArray(raw)) { raw[0] = "q"; raw[5] = 1; return String(raw.length); } return "n"; }
export function main(): string { const a: number[] = [1]; const r = f(a); return r + "|" + a.join(","); }`));
add("s_idiom_sort",M(`function f(raw: unknown): string { if (Array.isArray(raw)) { return raw.slice().sort().join(","); } return "n"; }
export function main(): string { return f([10,9,1,"b","a"]); }`));
add("s_idiom_sort_cmp",M(`function f(raw: unknown): string { if (Array.isArray(raw)) { return raw.slice().sort((a, b) => a - b).join(","); } return "n"; }
export function main(): string { return f([10,9,1,4294967296,2147483648]); }`));
add("s_idiom_spread",M(`function f(raw: unknown): string { if (Array.isArray(raw)) { const c = [...raw, 1]; return String(c.length); } return "n"; }
export function main(): string { return f([1,2]); }`));
add("s_idiom_destructure",M(`function f(raw: unknown): string { if (Array.isArray(raw)) { const [a, b] = raw; return String(a) + String(b); } return "n"; }
export function main(): string { return f([1,"z"]); }`));
add("s_idiom_destructure_for",M(`function f(raw: unknown): string { let t = ""; if (Array.isArray(raw)) { for (const [k, v] of raw) { t += k + "=" + v + ";"; } } return t; }
export function main(): string { return f([["a",1],["b",2]]); }`));
add("s_idiom_entries",M(`function f(raw: unknown): string { let t = ""; if (Array.isArray(raw)) { for (const [i, x] of raw.entries()) { t += i + ":" + x + ","; } } return t; }
export function main(): string { return f(["a","b"]); }`));
add("s_idiom_forin",M(`function f(raw: unknown): string { let t = ""; if (Array.isArray(raw)) { for (const k in raw) { t += k; } } return t; }
export function main(): string { return f(["a","b"]); }`));
add("s_idiom_includes",M(`function f(raw: unknown): string { return Array.isArray(raw) ? String(raw.includes(2)) + raw.indexOf(3) : "n"; }
export function main(): string { return f([1,2,3]); }`));
add("s_idiom_concat",M(`function f(raw: unknown): string { return Array.isArray(raw) ? String(raw.concat([9]).length) : "n"; }
export function main(): string { return f([1,2,3]); }`));
add("s_idiom_find",M(`function f(raw: unknown): string { return Array.isArray(raw) ? String(raw.find((x) => x.id === 2).id) : "n"; }
export function main(): string { return f([{id:1},{id:2}]); }`));
add("s_idiom_template",M("function f(raw: unknown): string { return Array.isArray(raw) ? `${raw.length}:${raw[0]}` : \"n\"; }\nexport function main(): string { return f([\"a\",\"b\"]); }"));
add("s_idiom_json_stringify",M(`function f(raw: unknown): string { return Array.isArray(raw) ? JSON.stringify(raw) : "n"; }
export function main(): string { return f([1,"a",{b:2}]); }`));
add("s_idiom_return_any_arr",M(`function f(raw: unknown): any[] { if (Array.isArray(raw)) { return raw; } return []; }
export function main(): string { return String(f([1,2]).length) + f(1).length; }`));
add("s_idiom_return_num_arr",M(`function f(raw: unknown): number[] { if (Array.isArray(raw)) { return raw; } return []; }
export function main(): string { return f([1,2]).join(",") + f(1).length; }`));
add("s_idiom_return_str_arr",M(`function f(raw: unknown): string[] { if (Array.isArray(raw)) { return raw; } return []; }
export function main(): string { return f(["a","b"]).join(",") + f(1).length; }`));
add("s_idiom_assign_typed",M(`function f(raw: unknown): string { if (Array.isArray(raw)) { const a: number[] = raw; return String(a[0] + 1); } return "n"; }
export function main(): string { return f([2147483647]); }`));
add("s_idiom_assign_typed_mul",M(`function f(raw: unknown): string { if (Array.isArray(raw)) { const a: number[] = raw; return String(a[0] * a[0]); } return "n"; }
export function main(): string { return f([65536]); }`));
add("s_idiom_assign_typed_wrongelems",M(`function f(raw: unknown): string { if (Array.isArray(raw)) { const a: number[] = raw; return String(a[0] + 1); } return "n"; }
export function main(): string { return f(["x"]); }`));
add("s_idiom_param_pass",M(`function sum(a: number[]): number { let t = 0; for (const x of a) { t += x; } return t; }
function f(raw: unknown): string { if (Array.isArray(raw)) { return String(sum(raw)); } return "n"; }
export function main(): string { return f([1,2,4294967296]); }`));
add("s_idiom_param_pass_i32",M(`function sum(a: number[]): number { let t = 0; for (const x of a) { t += x; } return t; }
function f(raw: unknown): string { if (Array.isArray(raw)) { return String(sum(raw)); } return "n"; }
export function main(): string { return f([2147483647,1]); }`));
// for...of over any[] (general RT-75 fix)
add("fo_anyarr_param",M(`function f(a: any[]): string { let t = ""; for (const x of a) { t += x + ","; } return t; }
export function main(): string { return f([1,"b",null,undefined,true]); }`));
add("fo_anyarr_literal_cast",M(`export function main(): string { let t = ""; for (const x of ([1,2] as any[])) { t += x; } return t; }`));
add("fo_anyarr_json",M(`export function main(): string { let t = 0; for (const x of (JSON.parse("[1,2,3]") as any[])) { t += x; } return String(t); }`));
add("fo_anyarr_break_continue",M(`function f(a: any[]): string { let t = ""; for (const x of a) { if (x === 2) continue; if (x === 4) break; t += x; } return t; }
export function main(): string { return f([1,2,3,4,5]); }`));
add("fo_anyarr_nested",M(`function f(a: any[][]): string { let t = 0; for (const r of a) { for (const x of r) { t += x; } } return String(t); }
export function main(): string { return f([[1,2],[3]]); }`));
add("fo_anyarr_mutate",M(`function f(a: any[]): string { let n = 0; for (const x of a) { if (n < 3) { a.push(x); } n++; } return String(n) + a.length; }
export function main(): string { return f([1,2]); }`));
add("fo_anyarr_closure",M(`function f(a: any[]): string { const fs: (() => any)[] = []; for (const x of a) { fs.push(() => x); } return fs.map((g) => String(g())).join(","); }
export function main(): string { return f([1,2,3]); }`));
add("fo_anyarr_destruct",M(`function f(a: any[]): string { let t = ""; for (const [k, v] of a) { t += k + v; } return t; }
export function main(): string { return f([["a",1],["b",2]]); }`));
add("fo_anyarr_gen",M(`function* g(a: any[]) { for (const x of a) { yield x; } }
export function main(): string { return Array.from(g([1,2,3])).join(","); }`));
add("fo_anyarr_gen_ret",M(`function f(a: any[]): string { const it = (function* () { for (const x of a) { yield x * 2; } })(); let t = ""; for (const y of it) { t += y; } return t; }
export function main(): string { return f([1,2,3]); }`));
add("fo_anyarr_async",M(`async function f(a: any[]): Promise<string> { let t = ""; for (const x of a) { t += await Promise.resolve(x); } return t; }
export async function main(): Promise<string> { return await f([1,2,3]); }`));
add("fo_anyarr_return_inside",M(`function f(a: any[]): any { for (const x of a) { if (x > 1) { return x; } } return -1; }
export function main(): string { return String(f([1,2,3])) + String(f([])); }`));
add("fo_anyarr_let_var",M(`function f(a: any[]): string { let t = ""; for (let x of a) { x = x + "!"; t += x; } return t; }
export function main(): string { return f(["a","b"]); }`));
add("fo_anyarr_Array_any",M(`function f(a: Array<any>): string { let t = ""; for (const x of a) { t += x; } return t; }
export function main(): string { return f([1,2]); }`));
add("fo_anyarr_readonly",M(`function f(a: readonly any[]): string { let t = ""; for (const x of a) { t += x; } return t; }
export function main(): string { return f([1,2]); }`));
add("fo_anyarr_union_undef",M(`function f(a: any[] | undefined): string { let t = ""; if (a) { for (const x of a) { t += x; } } return t; }
export function main(): string { return f([1,2]) + f(undefined); }`));
add("fo_empty_literal",M(`export function main(): string { let n = 0; for (const x of []) { n++; } return String(n); }`));
add("fo_new_array",M(`export function main(): string { const a = new Array(3); let n = 0; for (const x of a) { n++; } return String(n); }`));
add("fo_array_from",M(`export function main(): string { const a = Array.from({length: 3}); let n = 0; for (const x of a) { n++; } return String(n); }`));
add("fo_json_map",M(`export function main(): string { const a = JSON.parse("[[1,2],[3]]").map((r: any) => r.length); let t = 0; for (const x of a) { t += x; } return String(t); }`));
add("fo_sparse",M(`export function main(): string { const a: any[] = [1, , 3]; let t = ""; for (const x of a) { t += String(x) + ","; } return t; }`));
add("fo_holes_new",M(`export function main(): string { const a: any[] = new Array(2); a[1] = 5; let t = ""; for (const x of a) { t += String(x) + ","; } return t; }`));
add("fo_unknown_arr",M(`function f(a: unknown[]): string { let t = ""; for (const x of a) { t += typeof x; } return t; }
export function main(): string { return f([1,"a"]); }`));
add("fo_string_literal",M(`export function main(): string { let t = ""; for (const c of "ab") { t += c + "."; } return t; }`));
add("fo_any_tuple_arr",M(`function f(a: [any, any][]): string { let t = ""; for (const [k, v] of a) { t += k + v; } return t; }
export function main(): string { return f([["a",1]]); }`));
add("fo_tuple_any",M(`function f(a: [any, any]): string { let t = ""; for (const x of a) { t += x; } return t; }
export function main(): string { return f([1,2]); }`));
add("fo_arr_in_obj",M(`function f(o: { xs: any[] }): string { let t = ""; for (const x of o.xs) { t += x; } return t; }
export function main(): string { return f({ xs: [1,2,3] }); }`));
add("fo_param_default",M(`function f(a: any[] = [1,2]): string { let t = ""; for (const x of a) { t += x; } return t; }
export function main(): string { return f() + f([5]); }`));
add("fo_ret_call",M(`function g(): any[] { return [1,2,3]; }
export function main(): string { let t = 0; for (const x of g()) { t += x; } return String(t); }`));
add("fo_rest_param",M(`function f(...a: any[]): string { let t = ""; for (const x of a) { t += x; } return t; }
export function main(): string { return f(1,"a",2); }`));
add("fo_map_val",M(`export function main(): string { const m = new Map<string, any[]>(); m.set("k", [1,2]); let t = 0; for (const x of m.get("k") as any[]) { t += x; } return String(t); }`));
add("fo_sort_in_loop",M(`function f(a: any[]): string { let t = ""; for (const x of a.slice().sort()) { t += x; } return t; }
export function main(): string { return f([3,1,2]); }`));
add("fo_label",M(`function f(a: any[]): string { let t = ""; outer: for (const x of a) { for (const y of a) { if (y > x) continue outer; t += x + "" + y + ","; } } return t; }
export function main(): string { return f([1,2]); }`));
add("fo_try_finally",M(`function f(a: any[]): string { let t = ""; for (const x of a) { try { if (x === 2) throw new Error("e"); t += x; } catch (e) { t += "E"; } finally { t += ";"; } } return t; }
export function main(): string { return f([1,2,3]); }`));
}),
(function({add,PRE}){
const M=(body)=>`${PRE}${body}`;
const mk=(id,fn,calls)=>add(id,M(`${fn}\nexport function main(): string { return [${calls}].join("|"); }`));
// sequential / combined narrowing
mk("c_seq_nonnull_not_arr",`function f(v: number[] | string | null): string { if (v !== null && !Array.isArray(v)) { return v.toUpperCase(); } return "x"; }`,`f("a"), f([1]), f(null)`);
mk("c_seq_early_null",`function f(v: number[] | string | null): string { if (v === null) { return "null"; } if (Array.isArray(v)) { return String(v.length); } return v.toUpperCase(); }`,`f("a"), f([1,2]), f(null)`);
mk("c_seq_typeof_first",`function f(v: string | number | number[]): string { if (typeof v === "string") { return v; } if (Array.isArray(v)) { return String(v.length); } return String(v + 1); }`,`f("a"), f([1,2]), f(5)`);
mk("c_seq_isarray_first",`function f(v: string | number | number[]): string { if (Array.isArray(v)) { return String(v.length); } if (typeof v === "string") { return v; } return String(v + 1); }`,`f("a"), f([1,2]), f(5)`);
mk("c_seq_else_if",`function f(v: string | number | number[]): string { if (typeof v === "number") { return String(v * 2); } else if (Array.isArray(v)) { return String(v[0]); } else { return v.trim(); } }`,`f(" a "), f([7,2]), f(5)`);
mk("c_seq_and_typeof",`function f(v: string | number[]): string { return typeof v !== "string" && v.length > 1 ? "long" : "short"; }`,`f("abc"), f([1,2]), f([1])`);
mk("c_seq_not_arr_and_str",`function f(v: string | number[] | null): string { if (!Array.isArray(v) && v !== null) { return v.toUpperCase(); } return "other"; }`,`f("abc"), f([1,2]), f(null)`);
mk("c_seq_obj_unknown",`function f(v: unknown): string { if (typeof v === "object" && v !== null) { if (Array.isArray(v)) { return "arr" + v.length; } return "obj"; } return "prim"; }`,`f([1,2]), f({}), f(null), f(1)`);
mk("c_seq_unknown_not",`function f(v: unknown): string { if (!Array.isArray(v)) { return "no"; } return v.map((x) => String(x)).join(""); }`,`f([1,2]), f("s")`);
mk("c_seq_unknown_or_str",`function f(v: unknown): string { if (typeof v === "string" || Array.isArray(v)) { return String((v as any).length); } return "n"; }`,`f("abc"), f([1,2]), f(3)`);
mk("c_seq_T_arr_null",`function f<T>(v: T | T[] | null): string { if (v === null) { return "null"; } return Array.isArray(v) ? String(v.length) : String(v); }`,`f<number>(1), f<number>([1,2]), f<number>(null)`);
mk("c_seq_two_vars",`function f(a: unknown, b: unknown): string { if (Array.isArray(a) && Array.isArray(b)) { return String(a.length + b.length); } return "n"; }`,`f([1],[2,3]), f([1],5)`);
mk("c_seq_same_var_twice",`function f(a: unknown): string { if (Array.isArray(a) && Array.isArray(a)) { return String(a.length); } return "n"; }`,`f([1]), f(5)`);
mk("c_seq_neg_neg",`function f(a: unknown): string { if (!!Array.isArray(a)) { return String(a.length); } return "n"; }`,`f([1]), f(5)`);
mk("c_seq_in_arrow_param",`const g = (a: unknown): string => Array.isArray(a) ? String(a.length) : "n";\nfunction f(): string { return g([1,2]) + g(1); }`,`f()`);
mk("c_seq_in_method",`class K { items: unknown = [1,2,3]; size(): number { return Array.isArray(this.items) ? this.items.length : 0; } }\nfunction f(): string { return String(new K().size()); }`,`f()`);
mk("c_seq_in_method_else",`class K { items: unknown = 5; size(): number { return Array.isArray(this.items) ? this.items.length : -1; } }\nfunction f(): string { return String(new K().size()); }`,`f()`);
mk("c_seq_static",`class K { static items: unknown = [1,2]; static size(): number { return Array.isArray(K.items) ? K.items.length : -1; } }\nfunction f(): string { return String(K.size()); }`,`f()`);
mk("c_seq_getter",`class K { get items(): unknown { return [1,2]; } size(): number { return Array.isArray(this.items) ? this.items.length : -1; } }\nfunction f(): string { return String(new K().size()); }`,`f()`);
mk("c_seq_nested_path",`function f(o: { a: { b: unknown } }): string { return Array.isArray(o.a.b) ? String(o.a.b.length) : "n"; }`,`f({a:{b:[1,2]}}), f({a:{b:1}})`);
mk("c_seq_path_mutate_call",`function f(o: { v: unknown }): string { const reset = () => { o.v = 5; }; if (Array.isArray(o.v)) { reset(); return String(o.v.length); } return "n"; }`,`f({v:[1,2]})`);
mk("c_seq_path_mutate_inline",`function f(o: { v: unknown }): string { if (Array.isArray(o.v)) { o.v = 5; return String(o.v.length); } return "n"; }`,`f({v:[1,2]})`);
mk("c_seq_path_alias_mutate",`function f(o: { v: unknown }): string { const p = o; if (Array.isArray(o.v)) { p.v = "str"; return String(o.v.length); } return "n"; }`,`f({v:[1,2]})`);
mk("c_seq_call_mutates_let",`function f(): string { let v: unknown = [1,2]; const reset = () => { v = 5; }; if (Array.isArray(v)) { reset(); return String(v.length); } return "n"; }`,`f()`);
mk("c_seq_call_mutates_let_typeof",`function f(): string { let v: unknown = "ab"; const reset = () => { v = 5; }; if (typeof v === "string") { reset(); return String(v.length); } return "n"; }`,`f()`);
mk("c_seq_closure_after_reset",`function f(): string { let v: unknown = [1,2]; const reset = () => { v = 5; }; if (Array.isArray(v)) { const g = () => v.length; reset(); return String(g()); } return "n"; }`,`f()`);
mk("c_seq_loop_assign_later",`function f(): string { let v: unknown = [1,2]; let t = ""; for (let i = 0; i < 3; i++) { if (Array.isArray(v)) { t += v.length; v = "s"; } else { t += "S"; v = [i]; } } return t; }`,`f()`);
mk("c_seq_loop_outer_guard",`function f(): string { let v: unknown = [1,2]; let t = ""; if (Array.isArray(v)) { for (let i = 0; i < 2; i++) { t += v.map((x) => x).length; v = "s"; } } return t; }`,`f()`);
mk("c_seq_try",`function f(v: unknown): string { try { if (Array.isArray(v)) { return String(v.length); } throw new Error("x"); } catch (e) { return "caught"; } }`,`f([1]), f(1)`);
mk("c_seq_switch_fall",`function f(v: unknown, k: number): string { switch (k) { case 0: if (Array.isArray(v)) { return "a" + v.length; } break; case 1: return "one"; } return "d"; }`,`f([1,2],0), f(1,0), f([1],1)`);
mk("c_seq_dowhile",`function f(v: unknown): number { let n = 0; do { if (!Array.isArray(v)) break; n += v.length; v = v[0]; } while (n < 10); return n; }`,`f([[1],2]), f(3)`);
mk("c_seq_compound_nullish",`function f(v: unknown): string { v ??= []; return Array.isArray(v) ? String(v.length) : "n"; }`,`f(undefined), f([1,2]), f(3)`);
mk("c_seq_destr_assign",`function f(v: unknown): string { if (Array.isArray(v)) { [v] = [5]; return String(typeof v); } return "n"; }`,`f([1])`);
mk("c_seq_forof_assign",`function f(v: unknown): string { let t = ""; if (Array.isArray(v)) { for (v of [1,2]) { t += typeof v; } } return t; }`,`f([1])`);
mk("c_seq_logical_assign_in_cond",`function f(v: unknown): string { return Array.isArray(v) && (v = 5) && typeof v === "number" ? "ok" : "no"; }`,`f([1]), f(1)`);
mk("c_seq_ternary_chain",`function f(v: unknown): string { return Array.isArray(v) ? "arr" : typeof v === "string" ? "str" : typeof v === "number" ? "num" : "other"; }`,`f([1]), f("s"), f(2), f(null)`);
mk("c_seq_ternary_nested_len",`function f(a: unknown, b: unknown): number { return Array.isArray(a) ? (Array.isArray(b) ? a.length + b.length : a.length) : 0; }`,`f([1],[2,3]), f([1],1), f(1,[2])`);
mk("c_seq_generic_fn_arg",`function len<T>(x: T[]): number { return x.length; }\nfunction f(v: unknown): string { return Array.isArray(v) ? String(len(v)) : "n"; }`,`f([1,2]), f("s")`);
mk("c_seq_pass_as_unknown_arr",`function len(x: unknown[]): number { return x.length; }\nfunction f(v: unknown): string { return Array.isArray(v) ? String(len(v)) : "n"; }`,`f([1,2]), f("s")`);
mk("c_seq_pass_as_str_arr",`function join(x: string[]): string { return x.join("+"); }\nfunction f(v: unknown): string { return Array.isArray(v) ? join(v) : "n"; }`,`f(["a","b"]), f("s")`);
mk("c_seq_pass_as_num_arr_sum",`function sum(x: number[]): number { let t = 0; for (let i = 0; i < x.length; i++) { t += x[i]; } return t; }\nfunction f(v: unknown): string { return Array.isArray(v) ? String(sum(v)) : "n"; }`,`f([1,2,4294967296]), f([2147483647,1]), f("s")`);
mk("c_seq_pass_as_num_arr_strs",`function sum(x: number[]): number { let t = 0; for (let i = 0; i < x.length; i++) { t += x[i]; } return t; }\nfunction f(v: unknown): string { return Array.isArray(v) ? String(sum(v)) : "n"; }`,`f(["1","2"]), f([1.5,2.5])`);
mk("c_seq_obj_arr_elem",`function f(v: unknown): string { if (Array.isArray(v)) { const o: { id: number }[] = v; return String(o[0].id + 1); } return "n"; }`,`f([{id:2147483647}]), f([{id:1}])`);
mk("c_seq_obj_arr_elem_big",`function f(v: unknown): string { if (Array.isArray(v)) { const o: { id: number }[] = v; return String(o[0].id * 2); } return "n"; }`,`f([{id:2147483647}]), f([{id:4294967296}])`);
mk("c_seq_bool_arr",`function f(v: unknown): string { if (Array.isArray(v)) { const o: boolean[] = v; return String(o[0]); } return "n"; }`,`f([true]), f([1])`);
mk("c_seq_str_arr_wrong",`function f(v: unknown): string { if (Array.isArray(v)) { const o: string[] = v; return o[0].toUpperCase(); } return "n"; }`,`f(["a"])`);
mk("c_seq_str_arr_wrong_num",`function f(v: unknown): string { if (Array.isArray(v)) { const o: string[] = v; return String(o[0].length); } return "n"; }`,`f(["abc"]), f([5])`);
mk("c_seq_tuple_assign",`function f(v: unknown): string { if (Array.isArray(v)) { const o: [number, string] = v as [number, string]; return o[1] + o[0]; } return "n"; }`,`f([1,"s"])`);
mk("c_seq_returns_union",`function f(v: unknown): number[] | string { if (Array.isArray(v)) { return v; } return "s"; }`,`f([1,2]), f(1)`);
mk("c_seq_map_set_unknown",`function f(m: Map<string, unknown>): string { const v = m.get("k"); return Array.isArray(v) ? String(v.length) : "n"; }`,`f(new Map<string, unknown>([["k",[1,2]]])), f(new Map<string, unknown>())`);
mk("c_seq_obj_literal_prop_unknown",`function f(): string { const o = { v: [1,2] as unknown }; return Array.isArray(o.v) ? String(o.v.length) : "n"; }`,`f()`);
mk("c_seq_param_destructured",`function f({ v }: { v: unknown }): string { return Array.isArray(v) ? String(v.length) : "n"; }`,`f({v:[1,2]}), f({v:1})`);
mk("c_seq_param_array_destr",`function f([v]: [unknown]): string { return Array.isArray(v) ? String(v.length) : "n"; }`,`f([[1,2]]), f([1])`);
mk("c_seq_rest_param",`function f(...vs: unknown[]): string { return vs.map((v) => Array.isArray(v) ? "a" + v.length : "n").join(","); }`,`f([1],2,[3,4])`);
mk("c_seq_default_param",`function f(v: unknown = [1,2,3]): string { return Array.isArray(v) ? String(v.length) : "n"; }`,`f(), f(1)`);
mk("c_seq_async",`async function g(v: unknown): Promise<string> { await Promise.resolve(0); return Array.isArray(v) ? String(v.length) : "n"; }\nfunction f(): string { return "x"; }`,`f()`);
mk("c_seq_generator",`function* g(v: unknown) { if (Array.isArray(v)) { for (const x of v) { yield x; } } }\nfunction f(): string { return Array.from(g([1,2,3])).join(","); }`,`f()`);
mk("c_seq_string_index_big",`function f(v: unknown): string { if (Array.isArray(v)) { return v[1] + "!"; } return "n"; }`,`f(["a","b"]), f([1])`);
mk("c_seq_cond_expr_stmt",`function f(v: unknown): string { let n = 0; Array.isArray(v) && (n = v.length); return String(n); }`,`f([1,2]), f(3)`);
mk("c_seq_voidcall",`function f(v: unknown): string { let t = ""; Array.isArray(v) ? (t = String(v.length)) : (t = "n"); return t; }`,`f([1,2]), f(3)`);
mk("c_seq_while_cond_and",`function f(v: unknown): number { let n = 0; while (Array.isArray(v) && v.length > 0) { v = v.slice(1); n++; } return n; }`,`f([1,2,3]), f(5)`);
mk("c_seq_while_slice_unknown",`function f(v: unknown): number { let n = 0; while (Array.isArray(v)) { v = v.length > 1 ? v.slice(1) : null; n++; } return n; }`,`f([1,2,3]), f(5)`);
mk("c_seq_for_cond",`function f(v: unknown): number { let n = 0; for (let c = v; Array.isArray(c); c = c[0]) { n++; } return n; }`,`f([[[1]]]), f(5)`);
mk("c_seq_ro_param_unknown_arr",`function f(v: readonly unknown[] | string): string { return Array.isArray(v) ? "arr" : typeof v; }`,`f([1]), f("s")`);
mk("c_seq_readonly_arr_length",`function f(v: ReadonlyArray<number> | number): string { return Array.isArray(v) ? String(v.length) : String(v); }`,`f([1,2]), f(5)`);
mk("c_seq_array_generic_syntax",`function f(v: Array<number> | string): string { return Array.isArray(v) ? String(v.length) : v.toUpperCase(); }`,`f([1,2]), f("s")`);
mk("c_seq_array_of_union",`function f(v: (string | number)[] | string): string { return Array.isArray(v) ? v.map((x) => String(x)).join("") : v; }`,`f([1,"a"]), f("s")`);
mk("c_seq_array_of_arr_guard",`function f(v: (string[] | string)[]): string { return v.map((x) => Array.isArray(x) ? x.join("+") : x).join(","); }`,`f([["a","b"],"c"])`);
mk("c_seq_array_of_arr_guard_filter",`function f(v: (string[] | string)[]): string { return v.filter((x) => !Array.isArray(x)).length + ""; }`,`f([["a","b"],"c"])`);
mk("c_seq_reduce_guard",`function f(v: (number[] | number)[]): string { return String(v.reduce((a: number, x) => a + (Array.isArray(x) ? x.length : x), 0)); }`,`f([[1,2],5,[3]])`);
mk("c_seq_reduce_guard_big",`function f(v: (number[] | number)[]): string { return String(v.reduce((a: number, x) => a + (Array.isArray(x) ? x.length : x), 0)); }`,`f([4294967296,[3]])`);
mk("c_seq_object_union_member",`type Node = { kids: Node[] } | string;\nfunction count(n: Node): number { return typeof n === "string" ? 1 : n.kids.length; }\nfunction f(): string { return String(count("a") + count({ kids: [] })); }`,`f()`);
mk("c_seq_recursive",`type Tree = number | Tree[];\nfunction sum(t: Tree): number { return Array.isArray(t) ? t.reduce((a: number, x: Tree) => a + sum(x), 0) : t; }\nfunction f(): string { return String(sum([1,[2,[3]],4])); }`,`f()`);
mk("c_seq_recursive_flat",`type Tree = string | Tree[];\nfunction flat(t: Tree): string { return Array.isArray(t) ? t.map(flat).join("") : t; }\nfunction f(): string { return flat(["a",["b",["c"]]]); }`,`f()`);
mk("c_seq_discrim",`type A = { k: "a"; xs: number[] };\ntype B = { k: "b" };\nfunction f(v: A | B | number[]): string { if (Array.isArray(v)) { return "arr" + v.length; } return v.k; }`,`f({k:"a",xs:[]}), f({k:"b"}), f([1])`);
mk("c_seq_class_pair",`class P { n = 1 }\nclass Q { m = 2 }\nfunction f(v: P | Q | P[]): string { if (Array.isArray(v)) { return "arr" + v.length; } return v instanceof P ? "P" : "Q"; }`,`f(new P()), f(new Q()), f([new P()])`);
mk("c_seq_instanceof_arr",`function f(v: unknown): string { return v instanceof Array ? String(v.length) : "n"; }`,`f([1,2]), f(1)`);
mk("c_seq_in_op",`function f(v: { a: number } | number[]): string { return "a" in v ? String(v.a) : String(v.length); }`,`f({a:1}), f([1,2])`);
})
];
for (const h of hand) h({ add, PRE });

// ---- programs of the validation that fail for a reason that has nothing to do with the guard (checked one by one against the
// engine: an unsupported syntax, global or call-site typing). They stay out so that every disagreement of this fixture is
// about Array.isArray; docs/differential-tests.md lists the reasons.
const UNRELATED = {
  h_opt_chain_arg: "an object literal with an array into an optional `unknown` property is rejected at the call",
  h_opt_chain_arg_len: "same",
  h_T_extends: "`f<number[]>` against `T extends number | number[]`: int32[] does not satisfy the constraint",
  h_bare_T_return: "an array literal argument for `T = number[]` expects int32 elements (RT-156)",
  h_class_extends_array: "`class MyArr extends Array<number>` has no `push`",
  h_closure_param_reassigned: "narrowing kept in a closure after the last assignment of a parameter (TypeScript 5.4) is not modelled",
  h_promise_union: "the global `Promise` value is not defined",
  h_symbol_union: "the global `Symbol` is not defined",
  h_shadow_block: "`globalThis` is not defined",
  c_seq_recursive: "recursive type aliases",
  c_seq_recursive_flat: "recursive type aliases",
  c_seq_object_union_member: "recursive type aliases",
  c_seq_array_of_union: "array literal argument against a union parameter",
  c_seq_class_pair: "array literal argument against a union parameter",
  h_unknown_arr_elem: "array literal argument against a union parameter",
  h_unknown_arr_param: "array literal argument against a union parameter",
  c_seq_ro_param_unknown_arr: "array literal argument against a readonly parameter",
  c_seq_forof_assign: "destructuring assignment in a for...of head",
  c_seq_instanceof_arr: "`instanceof Array` is not supported",
  fo_sparse: "sparse array literal",
  fo_anyarr_async: "node prints the promise: the harness does not await main",
  s_idiom_entries: "`entries()` is not an array member of the engine",
};
for (const id of Object.keys(UNRELATED)) { if (!progs[id]) throw new Error("not a program: " + id); delete progs[id]; delete tagsOf[id]; }

// ---- curated rows (x.*): one complete body each. They pin the repros named in ROADMAP.md (RT-144 closed row, RT-160,
// RT-161, RT-77, RT-75).
const X = (name, body) => add("x." + name, PRE + body);
const call = (name, args) => args.map((a) => `${name}(${a})`).join(", ");
const main = (calls) => `export function main(): string { return [${calls}].join("|"); }`;
X("unknownArray.isArray", `function f(u: unknown): string { return Array.isArray(u) ? u.length + ":" + u.map((x) => String(x)).join("/") : typeof u; }\n${main(call("f", ['[1, "a", 4294967296]', '"s"', "undefined"]))}`);
X("unknownNullish.isArray", `function f(u: unknown): string { const w = u ?? []; return Array.isArray(w) ? String(w.length) : "other"; }\n${main(call("f", ["undefined", "5", "[1, 2]"]))}`);
X("strArray.isArray", `function f(w: string | number[]): string { return Array.isArray(w) ? "A" + w.length : w.toUpperCase(); }\n${main(call("f", ['"ab"', "[1, 2]"]))}`);
X("tNarrow.isArray", `function f<T>(v: T | T[]): T[] { return Array.isArray(v) ? v : [v]; }\n${main('f<number>(5).join(",") , f<number>([1, 2]).join(",")')}`);
X("bareT.isArray", `function f<T>(v: T): T { if (Array.isArray(v)) { return v; } return v; }\n${main(call("String", ["f<number>(1)"]))}`);
X("anyUntouched.isArray", `function f(x: any): string { if (Array.isArray(x)) { return x.name; } return "none"; }\n${main(call("f", ['{ name: "n" }', "5"]))}`);
X("readonlyElse.isArray", `function f(v: readonly number[] | string): string { if (!Array.isArray(v)) { return v.toUpperCase(); } return "arr"; }\n${main(call("f", ['"s"', "[1]"]))}`);
X("readonlyTrue.isArray", `function f(v: readonly number[] | string): string { return Array.isArray(v) ? String(v.length) : "s"; }\n${main(call("f", ['"s"', "[1, 2]"]))}`);
X("readonlyTuple.isArray", `function f(v: readonly [number, string] | string): string { if (!Array.isArray(v)) { return v.toUpperCase(); } return "arr"; }\n${main(call("f", ['"s"', '[1, "a"]']))}`);
X("shadowArray.isArray", `const Array = { isArray(x: unknown): boolean { return x === 1; } };\nfunction f(u: unknown): string { return Array.isArray(u) ? "yes" : "no"; }\n${main(call("f", ["1", "[1]"]))}`);
X("shadowParam.isArray", `function f(Array: { isArray: (x: unknown) => boolean }, u: unknown): string { return Array.isArray(u) ? "yes" : "no"; }\n${main(call("f", ["{ isArray: (x: unknown) => x === 1 }, 1", "{ isArray: (x: unknown) => x === 1 }, [1]"]))}`);
X("noArrayMember.isArray", `function f(w: string | number): string { return Array.isArray(w) ? String(w.length) : "n"; }\n${main(call("f", ['"ab"', "5"]))}`);
X("noArrayMemberNever.isArray", `function f(w: string | number): string | number { return Array.isArray(w) ? w : 0; }\n${main(call("f", ['"ab"', "5"]))}`);
X("eqTrue.isArray", `function f(u: unknown): string { return Array.isArray(u) === true ? String(u.length) : "n"; }\n${main(call("f", ["[1, 2]", "5"]))}`);
X("switchTrue.isArray", `function f(u: unknown): string { switch (true) { case Array.isArray(u): return String(u.length); default: return "n"; } }\n${main(call("f", ["[1, 2]", "5"]))}`);
X("elementAccess.isArray", `function f(a: unknown[]): string { return Array.isArray(a[0]) ? String(a[0].length) : "n"; }\n${main(call("f", ["[[1, 2]]", "[5]"]))}`);
X("optionalChain.isArray", `function f(o: { v: unknown } | undefined): string { if (Array.isArray(o?.v)) { return String(o.v.length); } return "n"; }\n${main(call("f", ["{ v: [1, 2] }", "{ v: 5 }", "undefined"]))}`);
X("mapGetUnknown.isArray", `function f(m: Map<string, unknown>): string { const v = m.get("k"); return Array.isArray(v) ? String(v.length) : "n"; }\n${main('f(new Map<string, unknown>([["k", [1, 2]]])), f(new Map<string, unknown>())')}`);
X("alias.isArray", `function f(u: unknown): string { const isArr = Array.isArray; return isArr(u) ? String(u.length) : "n"; }\n${main(call("f", ["[1, 2]", "5"]))}`);
X("recordAny.isArray", `function f(w: Record<string, any> | number[]): string { return Array.isArray(w) ? String(w.length) : String(Object.keys(w).length); }\n${main(call("f", ["{ a: 1 }", "[1, 2]"]))}`);
X("lengthObject.isArray", `function f(w: { length: number } | number[]): string { return Array.isArray(w) ? String(w.length) : String(w.length); }\n${main(call("f", ["{ length: 4 }", "[1, 2]"]))}`);
X("propPath.isArray", `function f(o: { v: unknown }): string { return Array.isArray(o.v) ? String(o.v.length) : "n"; }\n${main(call("f", ["{ v: [1, 2] }", "{ v: 5 }"]))}`);
X("thisPath.isArray", `class H { v: unknown; constructor(v: unknown) { this.v = v; } n(): string { return Array.isArray(this.v) ? String(this.v.length) : "n"; } }\n${main("new H([1, 2]).n(), new H(5).n()")}`);
X("killOnAssign.isArray", `function f(u: unknown): string { let v = u; if (Array.isArray(v)) { v = 5; return String(v.length); } return "n"; }\n${main(call("f", ["[1]"]))}`);
X("forOfAnyArray.isArray", `function f(u: unknown): string { let s = ""; if (Array.isArray(u)) { for (const x of u) s += String(x) + ","; } return s; }\n${main(call("f", ['[1, "b", 4294967296]', "5"]))}`);
// RT-77: the any-element arithmetic that the narrowed `unknown` now reaches (the same programs on `any` are equally wrong).
X("anyOr0.isArray", `function f(u: unknown): string { let s = ""; if (Array.isArray(u)) { for (const x of u) s += String(x | 0) + ","; } return s; }\n${main(call("f", ["[4294967296, 7, 2147483648]"]))}`);
X("anyMul.isArray", `function f(u: unknown): string { let s = ""; if (Array.isArray(u)) { for (const x of u) s += String(x * 4294967296) + ","; } return s; }\n${main(call("f", ["[4294967296, 2, 0.5]"]))}`);
X("anyShl.isArray", `function f(u: unknown): string { let s = ""; if (Array.isArray(u)) { for (const x of u) s += String(x << 1) + ","; } return s; }\n${main(call("f", ["[1073741824, 4294967296]"]))}`);
X("anyLooseEq.isArray", `function f(u: unknown): string { let s = ""; if (Array.isArray(u)) { for (const x of u) s += String(x == 1) + ","; } return s; }\n${main(call("f", ['["1", 1, true]']))}`);
X("anyOr0.anyParam", `function f(a: any): string { let s = ""; for (const x of a) s += String(x | 0) + ","; return s; }\n${main(call("f", ["[4294967296, 7, 2147483648]"]))}`);
// RT-77 (F2): the narrowed any[] is handed to a number[] parameter without a check, as an `any` value already is.
X("anyArrayToTyped.isArray", `function sum(x: number[]): number { let t = 0; for (let i = 0; i < x.length; i++) { t = t + x[i]; } return t; }\nfunction f(u: unknown): string { return Array.isArray(u) ? String(sum(u)) : "n"; }\n${main(call("f", ['["1", "2"]']))}`);
X("anyArrayToTyped.anyParam", `function sum(x: number[]): number { let t = 0; for (let i = 0; i < x.length; i++) { t = t + x[i]; } return t; }\nfunction f(a: any): string { return String(sum(a)); }\n${main(call("f", ['["1", "2"]']))}`);
// RT-75 / docs/lazy-for-of.md: a for...of over an array source iterates a snapshot (node sees what the body appends).
X("snapshotForOf.isArray", `function f(u: unknown): string { let n = 0; if (Array.isArray(u)) { for (const x of u) { if (n < 3) u.push(x); n++; } } return String(n); }\n${main(call("f", ["[1, 2]"]))}`);
X("snapshotForOf.numberArray", `function f(a: number[]): string { let n = 0; for (const x of a) { if (n < 3) a.push(x); n++; } return String(n); }\n${main(call("f", ["[1, 2]"]))}`);
// RT-75: a for...of over a string literal and a tuple stay compile errors.
X("forOfStringLiteral.plain", `function f(): string { let s = ""; for (const c of "ab") s += c + "."; return s; }\n${main("f()")}`);
X("forOfTuple.plain", `function f(): string { const t: [number, string] = [1, "b"]; let s = ""; for (const v of t) s += String(v); return s; }\n${main("f()")}`);

// ---- oracle: every program is checked in its own ts.Program (the verdict of a many-file program can depend on the others)
const opts = { strict: true, target: ts.ScriptTarget.ES2020, module: ts.ModuleKind.CommonJS, lib: ["lib.es2020.d.ts"], noEmit: true, types: [], skipLibCheck: true };
const host = ts.createCompilerHost(opts);
const libCache = new Map();
const baseGet = host.getSourceFile.bind(host);
host.getSourceFile = (name, lang, onError, shouldCreate) => {
  if (!/[\/]lib\.[^\/]*\.d\.ts$/.test(name)) return baseGet(name, lang, onError, shouldCreate);
  if (!libCache.has(name)) libCache.set(name, baseGet(name, lang, onError, shouldCreate));
  return libCache.get(name);
};
const PRIMITIVE = ts.TypeFlags.StringLike | ts.TypeFlags.NumberLike | ts.TypeFlags.BooleanLike | ts.TypeFlags.BigIntLike |
  ts.TypeFlags.ESSymbolLike | ts.TypeFlags.Null | ts.TypeFlags.Undefined | ts.TypeFlags.Void;
const ANY_OPERATORS = new Set([ts.SyntaxKind.PlusToken, ts.SyntaxKind.MinusToken, ts.SyntaxKind.AsteriskToken, ts.SyntaxKind.SlashToken,
  ts.SyntaxKind.PercentToken, ts.SyntaxKind.AsteriskAsteriskToken, ts.SyntaxKind.BarToken, ts.SyntaxKind.AmpersandToken,
  ts.SyntaxKind.CaretToken, ts.SyntaxKind.LessThanLessThanToken, ts.SyntaxKind.GreaterThanGreaterThanToken,
  ts.SyntaxKind.GreaterThanGreaterThanGreaterThanToken, ts.SyntaxKind.EqualsEqualsToken, ts.SyntaxKind.ExclamationEqualsToken,
  ts.SyntaxKind.LessThanToken, ts.SyntaxKind.GreaterThanToken, ts.SyntaxKind.LessThanEqualsToken, ts.SyntaxKind.GreaterThanEqualsToken]);
const isAnyish = (checker, t) => (t.flags & ts.TypeFlags.Any) !== 0 || (checker.isArrayType(t) && (checker.getTypeArguments(t)[0].flags & ts.TypeFlags.Any) !== 0);
const isTypedArray = (checker, t) => checker.isArrayType(t) && (checker.getTypeArguments(t)[0].flags & ts.TypeFlags.Any) === 0;
const isIsArrayCallee = (n) => ts.isPropertyAccessExpression(n) && ts.isIdentifier(n.expression) && n.expression.text === "Array" && n.name.text === "isArray";

function check(id, body) {
  const name = "/rt144/" + id + ".ts";
  const text = PRE + body;
  const sf = ts.createSourceFile(name, text, ts.ScriptTarget.ES2020, true);
  const h = Object.assign({}, host, {
    getSourceFile: (n, l, e, s) => (n === name ? sf : host.getSourceFile(n, l, e, s)),
    fileExists: (n) => n === name || host.fileExists(n),
    readFile: (n) => (n === name ? text : host.readFile(n)),
  });
  const prog = ts.createProgram([name], opts, h);
  const file = prog.getSourceFile(name);
  const diags = [...prog.getSyntacticDiagnostics(file), ...prog.getSemanticDiagnostics(file)];
  const codes = [...new Set(diags.map((d) => "TS" + d.code))];
  const checker = prog.getTypeChecker();
  const tags = new Set(tagsOf[id]);
  for (const code of codes) tags.add("tsc:" + code);
  let guards = 0;
  (function visit(n) {
    // Questions about the program text (axes of the guard) and the tsc type handed to Array.isArray.
    if (ts.isCallExpression(n) && isIsArrayCallee(n.expression) && n.arguments.length === 1) {
      guards++;
      const arg = n.arguments[0];
      if (ts.isElementAccessExpression(arg)) tags.add("isArrayElementAccess");
      if (ts.isPropertyAccessChain(arg) || ts.isElementAccessChain(arg)) tags.add("isArrayOptionalChain");
      const p = n.parent;
      if (ts.isBinaryExpression(p) && (p.operatorToken.kind === ts.SyntaxKind.EqualsEqualsEqualsToken || p.operatorToken.kind === ts.SyntaxKind.ExclamationEqualsEqualsToken)) tags.add("isArrayCompared");
      if (ts.isCaseClause(p)) tags.add("isArraySwitchCase");
      const t = checker.getTypeAtLocation(arg);
      const members = t.isUnion() ? t.types : [t];
      if (t.flags & ts.TypeFlags.Any) tags.add("argAny");
      else if (t.flags & ts.TypeFlags.Unknown) tags.add("argUnknown");
      else {
        if (t.isUnion()) tags.add("argUnion");
        if (members.some((m) => m.flags & ts.TypeFlags.TypeParameter)) tags.add("argTypeParam");
        if (members.length > 0 && members.every((m) => m.flags & PRIMITIVE)) tags.add("argNoArray");
        if (members.some((m) => m.flags & ts.TypeFlags.Object && (m.objectFlags & ts.ObjectFlags.Reference) && m.target && (m.target.objectFlags & ts.ObjectFlags.Tuple) && m.target.readonly)) tags.add("argReadonlyTuple");
        if (members.some((m) => checker.isArrayType(m) && m.symbol && m.symbol.name === "ReadonlyArray")) tags.add("argReadonlyArray");
        if (members.some((m) => m.flags & ts.TypeFlags.Object && !checker.isArrayType(m) && !checker.isTupleType(m) && (checker.getPropertyOfType(m, "length") || m.getStringIndexType()))) tags.add("argArrayLikeObject");
      }
    }
    // RT-77: an operand of type `any` in arithmetic, bitwise, relational or equality operators.
    if (ts.isBinaryExpression(n) && ANY_OPERATORS.has(n.operatorToken.kind) &&
        ((checker.getTypeAtLocation(n.left).flags | checker.getTypeAtLocation(n.right).flags) & (ts.TypeFlags.Any | ts.TypeFlags.Unknown))) tags.add("anyOperand");
    // RT-77: an `any` or `any[]` value handed, unchecked, to a parameter or a variable declared as an array of a type.
    if (ts.isCallExpression(n)) {
      const sig = checker.getResolvedSignature(n);
      if (sig) n.arguments.forEach((a, i) => {
        const prm = sig.parameters[i];
        if (!prm) return;
        const pt = checker.getTypeOfSymbolAtLocation(prm, n);
        if (isAnyish(checker, checker.getTypeAtLocation(a)) && isTypedArray(checker, pt)) tags.add("anyArrayToTyped");
      });
    }
    if (ts.isVariableDeclaration(n) && n.type && n.initializer && isAnyish(checker, checker.getTypeAtLocation(n.initializer)) &&
        isTypedArray(checker, checker.getTypeAtLocation(n.type))) tags.add("anyArrayToTyped");
    // docs/lazy-for-of.md: a for...of over an array whose body appends to it (the loop iterates a snapshot).
    if (ts.isForOfStatement(n) && n.getText().split(n.expression.getText() + ".push(").length > 1) tags.add("forOfBodyPush");
    if (ts.isClassDeclaration(n) && n.name && n.name.text === "Array") tags.add("classArrayShadow");
    if (ts.isPropertyAccessExpression(n) && isIsArrayCallee(n) && !(ts.isCallExpression(n.parent) && n.parent.expression === n)) tags.add("isArrayAlias");
    if (ts.isCallExpression(n) && ts.isIdentifier(n.expression) && n.expression.text !== "Array") {
      const sym = checker.getSymbolAtLocation(n.expression);
      const decl = sym && sym.valueDeclaration;
      if (decl && ts.isVariableDeclaration(decl) && decl.initializer && isIsArrayCallee(decl.initializer)) tags.add("isArrayAliasCall");
    }
    if (ts.isBinaryExpression(n) && ts.isIdentifier(n.right) && n.right.text === "Array" && n.operatorToken.kind === ts.SyntaxKind.InstanceOfKeyword) tags.add("instanceofArray");
    if (ts.isForOfStatement(n)) {
      const t = checker.getTypeAtLocation(n.expression);
      if (n.expression.kind === ts.SyntaxKind.StringLiteral) tags.add("forOfStringLiteral");
      else if (checker.isTupleType(t)) tags.add("forOfTuple");
      else if (checker.isArrayType(t)) tags.add("forOfArray");
    }
    ts.forEachChild(n, visit);
  })(file);
  if (guards === 0) tags.add("noIsArrayGuard");
  return { tsc: codes.join(","), tags: [...tags].sort() };
}

const ids = Object.keys(progs).map((id) => id).sort();
const outId = (id) => id.replace("_", ".");   // g_unk_cond -> g.unk_cond, so the group is the text before the first dot
const lines = [JSON.stringify({ header: true, typescript: ts.version, node: process.version, generator: "generate.js", prelude: PRE })];
const rows = [];
for (const id of ids) {
  const body = progs[id];
  const { tsc, tags } = check(id, body);
  let node = "";
  if (!tsc) {
    const js = ts.transpileModule(PRE + body, { compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2020 } }).outputText;
    try { node = String(vm.runInContext(js + "\nexports.main()", vm.createContext({ exports: {} }), { timeout: 2000 })); }
    catch (e) { node = "THROW " + e.message; }
  }
  rows.push({ id: outId(id), body, tsc, node, tags });
}
rows.sort((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));
for (const r of rows) lines.push(JSON.stringify(r));
fs.writeFileSync(out, lines.join("\n") + "\n");
console.log("programs", rows.length, "tsc-accepted", rows.filter((c) => !c.tsc).length, "typescript", ts.version, "node", process.version);
