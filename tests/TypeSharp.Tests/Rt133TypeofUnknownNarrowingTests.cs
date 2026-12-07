using Xunit;

namespace TypeSharp.Tests;

// RT-133: `typeof` narrows `unknown`, and `&&` / `||` keep every guard on their left side.
// Expected outputs come from node with TypeScript 5.9.3.
public sealed class Rt133TypeofUnknownNarrowingTests
{
    private static Task<string> Run(string source) => Rt08Harness.Run<string>(source);

    [Fact]
    public async Task Rt133_ReportedChainOnUnknownConst() => Assert.Equal("null 3 null null null", await Run("""
        function f(doc: Record<string, unknown>): number | null {
          const v: unknown = doc["RoomLeader"];
          return typeof v === "number" && Math.floor(v) === v && v > 0 ? v : null;
        }
        export function main(): string {
          return [String(f({})), String(f({ RoomLeader: 3 })), String(f({ RoomLeader: 2.5 })), String(f({ RoomLeader: "x" })), String(f({ RoomLeader: -4 }))].join(" ");
        }
        """));

    [Fact]
    public async Task Rt133_LoneNumberComparisonOnUnknownParam() => Assert.Equal("false,true,false,false,false,false", await Run("""
        function f(v: unknown): boolean { return typeof v === "number" && v > 0; }
        export function main(): string { return [f(undefined), f(3), f(-1), f("x"), f(null), f(NaN)].join(","); }
        """));

    [Fact]
    public async Task Rt133_StringLengthOnUnknown() => Assert.Equal("false,true,false,false", await Run("""
        function f(v: unknown): boolean { return typeof v === "string" && v.length > 0; }
        export function main(): string { return [f(undefined), f("ab"), f(""), f(3)].join(","); }
        """));

    [Fact]
    public async Task Rt133_NegatedOrChainEarlyReturn() => Assert.Equal("-1,4,-1,-1;0,3,0,0", await Run("""
        function f(v: unknown): number { if (typeof v !== "number" || v <= 0) return -1; return v + 1; }
        function g(v: unknown): number { return typeof v !== "number" || v <= 0 ? 0 : v; }
        export function main(): string { return [f(undefined), f(3), f(-2), f("x")].join(",") + ";" + [g(undefined), g(3), g(-2), g("x")].join(","); }
        """));

    [Fact]
    public async Task Rt133_BooleanBigintUndefinedStringOnUnknown() => Assert.Equal("T,F,B5,U,S3,?,?", await Run("""
        function f(v: unknown): string {
          if (typeof v === "boolean") return v ? "T" : "F";
          if (typeof v === "bigint") return "B" + (v + 1n);
          if (typeof v === "undefined") return "U";
          if (typeof v === "string") return "S" + v.length;
          return "?";
        }
        export function main(): string { return [f(true), f(false), f(4n), f(undefined), f("abc"), f(null), f(1)].join(","); }
        """));

    [Fact]
    public async Task Rt133_IfElseIfAndNestedTernary() => Assert.Equal("5,0,3,-1", await Run("""
        function f(v: unknown): number {
          if (typeof v === "number") { return v > 0 ? v : 0; }
          else if (typeof v === "string") { return v.length; }
          return -1;
        }
        export function main(): string { return [f(5), f(-5), f("abc"), f(null)].join(","); }
        """));

    [Fact]
    public async Task Rt133_TwoVariableTypeofChain() => Assert.Equal("0,4,0,0;-1,3,-1,-1", await Run("""
        function f(a: unknown, b: unknown): number { return typeof a === "number" && typeof b === "number" && a + b > 3 ? a * b : 0; }
        function g(a: unknown, b: unknown): number { return typeof a !== "number" || typeof b !== "number" || a + b <= 3 ? -1 : a - b; }
        export function main(): string { return [f(1, 2), f(2, 2), f("a", 2), f(2, "b")].join(",") + ";" + [g(1, 2), g(5, 2), g("a", 2), g(2, "b")].join(","); }
        """));

    [Fact]
    public async Task Rt133_TwoNullableGuardsInOneChain() => Assert.Equal("4,-1,-1", await Run("""
        class N { n: number = 2; }
        function f(a: N | null, b: N | null): number { return a != null && b != null && a.n + b.n > 3 ? a.n + b.n : -1; }
        export function main(): string { return [f(new N(), new N()), f(null, new N()), f(new N(), null)].join(","); }
        """));

    [Fact]
    public async Task Rt133_GuardAfterWriteInLeftOperandIsHonoured() => Assert.Equal("ab1,false", await Run("""
        function f(v: unknown): string { let w: unknown = v; return String(typeof w === "number" && (w = "ab") !== null && typeof w === "string" && w + 1); }
        export function main(): string { return f(1) + "," + f("x"); }
        """));

    [Fact]
    public async Task Rt133_GuardAfterWriteInLeftOperandOnUnion() => Assert.Equal("ab1", await Run("""
        function f(v: number | string): string { let w: number | string = v; return String(typeof w === "number" && (w = "ab") !== null && typeof w === "string" && w + 1); }
        export function main(): string { return f(1); }
        """));

    [Fact]
    public void Rt133_WriteInLeftOperandRemovesTheGuard() => Assert.NotEmpty(Rt08Harness.Errors("""
        function f(v: unknown): string { let w: unknown = v; return String(typeof w === "number" && (w = "ab") && w + 1); }
        """));

    [Fact]
    public void Rt133_ElseBranchStaysUnknown() => Assert.NotEmpty(Rt08Harness.Errors("""
        function f(v: unknown): number { if (typeof v === "number") { return 1; } else { return v + 1; } }
        """));

    [Theory]
    [InlineData("object", "v.length")]
    [InlineData("symbol", "v + 1")]
    public void Rt133_ObjectAndSymbolStayUnknown(string kind, string use) => Assert.NotEmpty(Rt08Harness.Errors(
        "function f(v: unknown): number { if (typeof v === \"" + kind + "\") { return " + use + "; } return 0; }"));
}
