using Xunit;

namespace TypeSharp.Tests;

// RT-144: `Array.isArray(x)` is a type guard `x is any[]` (tsc 5.9.3). `unknown` narrows to `any[]` on the true branch;
// a union keeps its array-like members on the true branch and drops them on the false branch; `any` and a bare type
// parameter stay un-narrowed; a shadowed `Array` is not the guard. The same NullCheckNarrowing machinery as typeof carries
// negation, `&&`, `||`, `?:`, early return, loops, closures and member paths. Expected values are node's.
public sealed class Rt144IsArrayNarrowingTests
{
    private static Task<string> Run(string source) => Rt08Harness.Run<string>(source);

    private static void Compiles(string source) => Assert.Empty(Rt08Harness.Errors(source));

    private static void Rejected(string source, string fragment) =>
        Assert.Contains(Rt08Harness.Errors(source), e => e.Contains(fragment, StringComparison.Ordinal));

    // ---- unknown ----

    [Fact]
    public async Task Unknown_TrueBranchIsAnyArray_FalseBranchStaysUnknown()
    {
        // node: len2:1/a|string|undefined
        Assert.Equal("len2:1/a|string|undefined", await Run("""
            function f(u: unknown): string {
              if (Array.isArray(u)) return "len" + u.length + ":" + u.map(x => String(x)).join("/");
              return typeof u;
            }
            export function main(): string { return [f([1, "a"]), f("s"), f(undefined)].join("|"); }
            """));
    }

    [Fact]
    public async Task Unknown_NullishJoinThenGuard()
    {
        // node: 0|-1|2|d
        Assert.Equal("0|-1|2|d", await Run("""
            function f(u: unknown): number { const w = u ?? []; return Array.isArray(w) ? w.length : -1; }
            function g(u: unknown): string { const w = u ?? "d"; return Array.isArray(w) ? "arr" : String(w); }
            export function main(): string { return [String(f(undefined)), String(f(5)), String(f([1, 2])), g(undefined)].join("|"); }
            """));
    }

    [Fact]
    public async Task Unknown_ElementsAreAny_SoMemberReadsCompile()
    {
        // node: a,b|1,2
        Assert.Equal("a,b|1,2", await Run("""
            function f(u: unknown): string {
              if (Array.isArray(u)) return u.map(x => x.name).join(",") + "|" + u.map(x => x.n).join(",");
              return "no";
            }
            export function main(): string { return f([{ name: "a", n: 1 }, { name: "b", n: 2 }]); }
            """));
    }

    [Fact]
    public async Task Unknown_ForOfOverTheNarrowedValue()
    {
        // node: 1,b,4294967296
        Assert.Equal("1,b,4294967296", await Run("""
            function f(u: unknown): string {
              const out: string[] = [];
              if (Array.isArray(u)) { for (const x of u) out.push(String(x)); }
              return out.join(",");
            }
            export function main(): string { return f([1, "b", 4294967296]) + (f("x") === "" ? "" : "!"); }
            """));
    }

    [Fact]
    public async Task NullableUnknown_MapGetAndOptionalProperty()
    {
        // `Map<string, unknown>.get` and an optional `unknown` property are `unknown?` here; tsc absorbs the nullish part into
        // `unknown`, so the guard narrows them like `unknown`. node: 2|n|3|n
        Assert.Equal("2|n|3|n", await Run("""
            function g(m: Map<string, unknown>): string { const v = m.get("k"); return Array.isArray(v) ? String(v.length) : "n"; }
            function h(o: { items?: unknown }): string { const v = o.items; return Array.isArray(v) ? String(v.length) : "n"; }
            export function main(): string {
              const m = new Map<string, unknown>([["k", [1, 2]]]);
              const e = new Map<string, unknown>();
              const o: { items?: unknown } = JSON.parse("{\"items\":[1,2,3]}");
              return [g(m), g(e), h(o), h({})].join("|");
            }
            """));
    }

    [Fact]
    public async Task Unknown_JsonParseStoredAsUnknown()
    {
        // node: 3|obj
        Assert.Equal("3|obj", await Run("""
            function f(text: string): string {
              const v: unknown = JSON.parse(text);
              return Array.isArray(v) ? String(v.length) : "obj";
            }
            export function main(): string { return f("[1,2,3]") + "|" + f('{"a":1}'); }
            """));
    }

    // ---- unions ----

    [Fact]
    public async Task StringOrNumberArray_ElseBranchIsString()
    {
        // node: AB|A2
        Assert.Equal("AB|A2", await Run("""
            function f(w: string | number[]): string { return Array.isArray(w) ? "A" + w.length : w.toUpperCase(); }
            export function main(): string { return f("ab") + "|" + f([1, 2]); }
            """));
    }

    [Fact]
    public async Task NullableAndOptionalArrays_FilterAndRemove()
    {
        // node: 2|none|3|undef
        Assert.Equal("2|none|3|undef", await Run("""
            function f(w: string[] | string | null): string { return Array.isArray(w) ? String(w.length) : w === null ? "none" : String(w.length); }
            function g(w: number[] | undefined): string { return Array.isArray(w) ? "arr" : w === undefined ? "undef" : "?"; }
            export function main(): string { return [f(["a", "b"]), f(null), f("abc"), g(undefined)].join("|"); }
            """));
    }

    [Fact]
    public async Task GenericUnion_TrueIsTheArray_FalseIsT()
    {
        // node: 5|1,2|a
        Assert.Equal("5|1,2|a", await Run("""
            function one<T>(v: T | T[]): T[] { return Array.isArray(v) ? v : [v]; }
            function first<T>(v: T | T[]): T { if (Array.isArray(v)) return v[0]; return v; }
            export function main(): string {
              return one<number>(5).join(",") + "|" + one<number>([1, 2]).join(",") + "|" + first<string>(["a", "b"]);
            }
            """));
    }

    [Fact]
    public void BareTypeParameter_AndAny_AreNotNarrowed()
    {
        // A bare T narrowed to any[] would break `return v` as T; `any` narrowed to any[] would reject `.name`.
        Compiles("""
            function g<T>(v: T): T { if (Array.isArray(v)) { return v; } return v; }
            export function main(): string { return String(g<number>(1)); }
            """);
        Compiles("""
            function f(x: any): string { if (Array.isArray(x)) { return x.name; } return ""; }
            export function main(): string { return f({ name: "n" }); }
            """);
    }

    [Fact]
    public void ReadonlyArray_StaysOnBothBranches_AsInTsc()
    {
        // tsc keeps `readonly number[]` in the false branch: `v.toUpperCase()` is rejected there, `v.length` is fine on both.
        Compiles("""
            function f(v: readonly number[] | string): string { if (Array.isArray(v)) return "a" + v.length; return "s"; }
            export function main(): string { return f([1]); }
            """);
        Rejected("""
            function f(v: readonly number[] | string): string { if (!Array.isArray(v)) return v.toUpperCase(); return "a"; }
            export function main(): string { return f("x"); }
            """, "No member 'toUpperCase'");
    }

    [Fact]
    public async Task ReadonlyArrayOrString_TrueBranchKeepsTheArray()
    {
        // node: 2|s
        Assert.Equal("2|s", await Run("""
            function f(v: readonly number[] | string): string { return Array.isArray(v) ? String(v.length) : "s"; }
            export function main(): string { return f([1, 2]) + "|" + f("x"); }
            """));
    }

    [Fact]
    public async Task TupleAndObjectUnions_FilterByArrayness()
    {
        // node: 2|Q|7|k
        Assert.Equal("2|Q|7|k", await Run("""
            interface Item { name: string }
            function t(v: [number, string] | string): string { return Array.isArray(v) ? String(v.length) : v.toUpperCase(); }
            function o(v: Item | Item[]): string { return Array.isArray(v) ? String(v.length + 6) : v.name; }
            export function main(): string {
              const items: Item[] = [{ name: "a" }];
              return [t([1, "a"]), t("q"), o(items), o({ name: "k" })].join("|");
            }
            """));
    }

    [Fact]
    public async Task ArrayOrSet_MapAndRecord_AreFilteredOut()
    {
        // node: 2|3|4|5
        Assert.Equal("2|3|4|5", await Run("""
            function s(v: Set<number> | number[]): number { return Array.isArray(v) ? v.length : v.size + 2; }
            function m(v: Map<string, number> | number[]): number { return Array.isArray(v) ? v.length : v.size + 2; }
            function r(v: Record<string, number> | number[]): number { return Array.isArray(v) ? v.length : v["k"] + 3; }
            export function main(): string {
              const mm = new Map<string, number>();
              mm.set("a", 1);
              return [s([1, 2]), m(mm), r({ k: 1 }), s(new Set<number>([1, 2, 3]))].join("|");
            }
            """));
    }

    [Fact]
    public void UnionWithoutArrayMember_IsNotNarrowed_Rt160()
    {
        // tsc: `(string & any[]) | (number & any[])`; the engine has no union of intersections, so the true branch keeps the
        // union (LOUD, never wrong) and `w` stays usable as the union elsewhere.
        Rejected("""
            function f(w: string | number): string { return Array.isArray(w) ? String(w.length) : "n"; }
            export function main(): string { return f("a"); }
            """, "No member 'length'");
        Compiles("""
            function f(w: string | number): number | string { return Array.isArray(w) ? w : 0; }
            export function main(): string { return String(f("a")); }
            """);
    }

    [Fact]
    public void ObjectTypesThatAnArrayCouldSatisfy_StayOnBothSides()
    {
        // `any[]` is assignable to `{ length: number }`: tsc keeps it on the false branch too. Types with a required member
        // that Array lacks never are arrays. The array members come from the binder's array member table.
        Compiles("""
            interface L { length: number }
            function f(w: L | number[]): number { if (Array.isArray(w)) return w.length; return w.length; }
            export function main(): string { return String(f([1])); }
            """);
        Compiles("""
            function f(w: { name: string } | number[]): string { if (Array.isArray(w)) return String(w.length); return w.name; }
            export function main(): string { return f({ name: "n" }); }
            """);
        // `{ name: string }` is not an array, so the true branch is exactly number[].
        Compiles("""
            function f(w: { name: string } | number[]): number[] { if (Array.isArray(w)) { const a: number[] = w; return a; } return []; }
            export function main(): string { return String(f([1]).length); }
            """);
        // `{ length: number }` may be an array: the true branch keeps it, so it is not assignable to number[].
        Rejected("""
            interface L { length: number }
            function f(w: L | number[]): number[] { if (Array.isArray(w)) { const a: number[] = w; return a; } return []; }
            export function main(): string { return String(f([1]).length); }
            """, "number[]");
    }

    public static IEnumerable<object[]> ArrayMembers() =>
        new[]
        {
            "length", "at", "concat", "copyWithin", "every", "fill", "filter", "find", "findIndex", "findLast", "findLastIndex",
            "flat", "flatMap", "forEach", "includes", "indexOf", "join", "lastIndexOf", "map", "pop", "push", "reduce",
            "reverse", "shift", "slice", "some", "sort", "splice", "toReversed", "toSorted", "toSpliced", "unshift", "with"
        }.Select(n => new object[] { n });

    [Theory]
    [MemberData(nameof(ArrayMembers))]
    public void AnInterfaceWhoseOnlyRequiredMemberIsAnArrayMember_MayBeAnArray(string member)
    {
        // The set of array member names is the table BindArrayMember resolves from (no second list in the guard): a type
        // requiring only such a member stays on the true branch, so it is not assignable to number[].
        Rejected($$"""
            interface X { {{member}}: any }
            function f(w: X | number[]): number[] {
              if (Array.isArray(w)) { const a: number[] = w; return a; }
              return [];
            }
            export function main(): string { return String(f([1]).length); }
            """, "number[]");
    }

    [Fact]
    public void AnInterfaceRequiringAMemberArrayLacks_IsNeverAnArray()
    {
        Compiles("""
            interface X { zzzNotAnArrayMember: any }
            function f(w: X | number[]): number[] {
              if (Array.isArray(w)) { const a: number[] = w; return a; }
              return [];
            }
            export function main(): string { return String(f([1]).length); }
            """);
    }

    // ---- shadowing ----

    [Fact]
    public void ShadowedArray_IsNotTheGuard()
    {
        Rejected("""
            const Array = { isArray(x: unknown): boolean { return true; } };
            function f(u: unknown): number { return Array.isArray(u) ? u.length : 0; }
            export function main(): string { return String(f(1)); }
            """, "No member 'length'");
        Rejected("""
            function f(Array: { isArray(x: unknown): boolean }, u: unknown): number { return Array.isArray(u) ? u.length : 0; }
            export function main(): string { return String(f({ isArray: () => true }, 1)); }
            """, "No member 'length'");
        Rejected("""
            export function main(): string {
              const Array = { isArray(x: unknown): boolean { return true; } };
              const u: unknown = [1];
              return Array.isArray(u) ? String(u.length) : "no";
            }
            """, "No member 'length'");
    }

    [Fact]
    public void OtherCallsAreNotTheGuard()
    {
        // `o.isArray(v)`, `Array.isArray?.(v)` and a two-argument call are not Array.isArray(v); `Array.isArray` as a value is
        // known-limits class isarray-alias (RT-160), loud.
        Rejected("""
            const o = { isArray(x: unknown): boolean { return true; } };
            function f(u: unknown): number { return o.isArray(u) ? u.length : 0; }
            export function main(): string { return String(f(1)); }
            """, "No member 'length'");
        Rejected("""
            function f(u: unknown): number { const isArr = Array.isArray; return isArr(u) ? u.length : 0; }
            export function main(): string { return String(f([1])); }
            """, "No member 'length'");
    }

    // ---- condition forms ----

    [Fact]
    public async Task EveryConditionForm_NegationAndOrConditionalEarlyReturn()
    {
        // node: 2|x|1|1|z|3|q
        Assert.Equal("2|x|1|1|z|3|q", await Run("""
            function neg(u: unknown): string { if (!Array.isArray(u)) return "x"; return String(u.length); }
            function andd(u: unknown): number { return Array.isArray(u) && u.length > 0 ? u.length : 0; }
            function orr(u: unknown): number { return !Array.isArray(u) || u.length === 0 ? 0 : u.length; }
            function elseb(u: unknown): string { if (Array.isArray(u)) { return "arr"; } else { return typeof u === "string" ? "z" : "other"; } }
            function early(w: string | number[]): string { if (!Array.isArray(w)) return w.toUpperCase(); return String(w.length); }
            function loop(u: unknown): number { let n = 0; let cur: unknown = u; while (Array.isArray(cur)) { n++; cur = cur[0]; } return n; }
            export function main(): string {
              return [neg([1, 2]), neg(1), String(andd([5])), String(orr([5])), elseb("s"),
                String(loop([[[1]]])), early("q").toLowerCase()].join("|");
            }
            """));
    }

    [Fact]
    public async Task ClosureCapturesNarrowedConst_AndFilterCallback()
    {
        // node: 2|3
        Assert.Equal("2|3", await Run("""
            function f(u: unknown): number { const v = u; if (Array.isArray(v)) { const g = () => v.length; return g(); } return -1; }
            export function main(): string {
              const rows: unknown[] = [[1], 2, [3, 4, 5], "s"];
              const arrays = rows.filter(Array.isArray);
              return String(f([1, 2])) + "|" + String(arrays.map(a => a.length).reduce((x, y) => x + y, 0) - 1);
            }
            """));
    }

    // ---- paths ----

    [Fact]
    public async Task MemberPaths_ObjectAndThis()
    {
        // node: 2|-1|3|-1
        Assert.Equal("2|-1|3|-1", await Run("""
            class H {
              v: unknown;
              constructor(v: unknown) { this.v = v; }
              n(): number { return Array.isArray(this.v) ? this.v.length : -1; }
            }
            function g(o: { v: unknown }): number { return Array.isArray(o.v) ? o.v.length : -1; }
            export function main(): string {
              return [g({ v: [1, 2] }), g({ v: 5 }), new H([1, 2, 3]).n(), new H("s").n()].join("|");
            }
            """));
    }

    // ---- narrowing is killed by writes ----

    [Fact]
    public void AssignmentInsideTheGuardedBranch_ResetsTheNarrowing()
    {
        Rejected("""
            export function main(): string {
              let v: unknown = [1];
              if (Array.isArray(v)) { v = 5; return String(v.length); }
              return "no";
            }
            """, "No member 'length'");
        Compiles("""
            export function main(): string {
              let v: unknown = [1];
              if (Array.isArray(v)) { const n = v.length; v = 5; return String(n); }
              return "no";
            }
            """);
    }

    [Fact]
    public void ClosureThatMayRunAfterALaterWrite_DoesNotSeeTheNarrowing()
    {
        Rejected("""
            export function main(): string {
              let v: unknown = [1];
              if (Array.isArray(v)) { const g = () => v.length; v = 5; return String(g()); }
              return "no";
            }
            """, "No member 'length'");
    }

    // ---- the nine Backends shapes (SKYNET battlerite) compile and run without `as unknown[]` ----

    [Fact]
    public async Task BackendsShapes_WithoutTheCasts()
    {
        // node: 1,2|a:1,b:2|3|2|5|ok
        Assert.Equal("1,2|a:1,b:2|3|2|5|ok", await Run("""
            const MAX_LIST = 64;
            function safeId(x: unknown): number | null { return typeof x === "number" && x > 0 ? x : null; }
            function anyId(x: unknown): number | null { return typeof x === "number" || typeof x === "string" ? Number(x) : null; }
            function ids(raw: unknown): number[] {
              const out: number[] = [];
              if (Array.isArray(raw)) {
                for (const item of raw) {
                  const id = safeId(item);
                  if (id != null && out.length < MAX_LIST) out.push(id);
                }
              }
              return out;
            }
            function names(raw: unknown): { name: string; id: number }[] {
              const out: { name: string; id: number }[] = [];
              if (Array.isArray(raw)) {
                for (const name of raw) {
                  if (typeof name === "string" && name.length <= 64 && out.length < MAX_LIST) out.push({ name, id: out.length + 1 });
                }
              }
              return out;
            }
            function rows(value: unknown): unknown[] | null {
              return Array.isArray(value) && value.length <= 10 ? value : null;
            }
            function objects(value: unknown, max: number): Record<string, unknown>[] {
              const out: Record<string, unknown>[] = [];
              if (Array.isArray(value)) {
                for (const item of value) {
                  if (item != null && typeof item === "object" && !Array.isArray(item) && out.length < max) out.push(item as Record<string, unknown>);
                }
              }
              return out;
            }
            function users(raw: unknown): number {
              if (!Array.isArray(raw)) return 0;
              let n = 0;
              for (const item of raw) { const id = anyId(item); if (id != null) n += id; }
              return n;
            }
            export function main(): string {
              const a = names(["a", "b"]).map(n => n.name + ":" + n.id).join(",");
              const r = rows([1, 2]);
              return [ids([1, 0, 2, "x"]).join(","), a, String(users([1, "2"])), String(objects([{ k: 1 }, [1], 5, { k: 2 }], 9).length),
                String(r === null ? -1 : r.length + 3), rows(null) === null ? "ok" : "bad"].join("|");
            }
            """));
    }
}
