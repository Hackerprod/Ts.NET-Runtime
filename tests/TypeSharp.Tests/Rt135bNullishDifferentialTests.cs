using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TypeSharp.Hosting;
using Xunit;

namespace TypeSharp.Tests;

// RT-135b: differential test of the type of `a ?? b`. Fixtures/NullishJoin/cases.jsonl holds generated programs (left
// types x right operands x forms x positions x consumers, plus exhaustive families for the shapes that regressed or stayed
// open) with the verdict of tsc 5.9.3 --strict, the output of node and the tags computed by generate.js; this test needs
// neither node nor tsc. Every disagreement between the engine and the oracle must be claimed by a class of
// Fixtures/NullishJoin/known-limits.tsv (by kind, id, detail and generator tags), and a class that no longer disagrees
// must be removed from it.
public sealed class Rt135bNullishDifferentialTests
{
    private sealed record Case(string Id, string Source, bool TscAccepts, string Node, string Tags);

    private sealed record Outcome(Case Case, string Kind, string Detail);

    private sealed record Limit(string Class, string Kind, string Rt, string Reason, Regex Id, Regex Detail, Regex Tags);

    // Curated programs that still disagree with the oracle: each is a documented limit (see known-limits.tsv).
    private static readonly HashSet<string> KnownCurated = new(StringComparer.Ordinal)
    {
        "x.ifaceInstanceof.narrow", "x.ifaceInstanceof.conditional", "x.ifaceIn.narrow", "x.wrongMember.array", "x.wrongMember.object",
        "x.unknownArray.isArray", "x.unknownLeft.toString", "x.setUnrelated.size", "x.setAnyAbsorbed.add", "x.int32Length.addBig",
        "x.int32Index.addBig", "x.assign.noNarrow", "x.arrDiffElem.join", "x.methodLiteral.classTarget",
        "x.methodLiteral.plus", "x.defaultParam.nullish", "x.typeofParam.litAdd", "x.typeofParam.litMul",
        "x.methodLiteral.times", "x.methodLiteral.compare", "x.methodLiteral.walkPlus", "x.genericBody.restTruthy", "x.int64Wrap.map", "x.unknownLeft.isArrayString"
    };

    // The repros of the ticket: they must stay in the fixture (a deleted row would hide a regression).
    private static readonly string[] RequiredCurated =
    {
        "x.numUndefined.add", "x.nonNullable.add", "x.strNumDefault.typeof", "x.unresolvedT.member", "x.literalWidening.assign",
        "x.objectContext.member", "x.nullishAssign.reject", "x.setNew.add", "x.ifaceClass.member", "x.genericBody.typeofNumber",
        "x.spread.only", "x.methodLiteral.arrow", "x.productionStats.requested", "x.productionMatch.count",
        "x.typeofParam.litEq", "x.typeofParam.litNe", "x.typeofParam.litAdd", "x.typeofParam.litMul", "x.typeofParam.litTruthy"
    };

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "NullishJoin", name);

    private static List<Case> LoadCases()
    {
        var lines = File.ReadAllLines(FixturePath("cases.jsonl"));
        var header = JsonDocument.Parse(lines[0]).RootElement;
        var prelude = header.GetProperty("prelude").GetString()!;
        var cases = new List<Case>();
        foreach (var line in lines.Skip(1).Where(l => l.Length > 0))
        {
            var e = JsonDocument.Parse(line).RootElement;
            var tags = " " + string.Join(' ', e.GetProperty("tags").EnumerateArray().Select(t => t.GetString())) + " ";
            cases.Add(new Case(e.GetProperty("id").GetString()!, prelude + e.GetProperty("body").GetString(),
                e.GetProperty("tsc").GetString()!.Length == 0, e.GetProperty("node").GetString()!, tags));
        }

        return cases;
    }

    private static List<Limit> LoadLimits() => File.ReadAllLines(FixturePath("known-limits.tsv"))
        .Where(l => l.Length > 0 && !l.StartsWith('#'))
        .Select(l => l.Split('\t'))
        .Select(f => new Limit(f[0], f[1], f[2], f[3], new Regex(f[4], RegexOptions.CultureInvariant),
            new Regex(f.Length > 5 && f[5].Length > 0 ? f[5] : ".*", RegexOptions.CultureInvariant | RegexOptions.Singleline),
            new Regex(f.Length > 6 && f[6].Length > 0 ? f[6] : ".*", RegexOptions.CultureInvariant)))
        .ToList();

    // The engine side: a compile failure is a rejection, anything else is the output of main().
    private static async Task<(bool Compiled, string Text)> RunEngine(string source)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt135b-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"), source);
            TypeSharpRuntime runtime;
            try
            {
                runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName).BuildAsync();
            }
            catch (Exception ex)
            {
                return (false, ex.Message.Replace("\r", " ").Replace("\n", " | "));
            }

            await using (runtime)
            {
                try { return (true, await runtime.InvokeAsync<string>("app", "main")); }
                catch (Exception ex) { return (true, "THROW " + ex.Message.Replace("\r", " ").Replace("\n", " | ")); }
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static Outcome? Compare(Case c, bool compiled, string text)
    {
        if (!c.TscAccepts)
            return compiled ? new Outcome(c, "LENIENT", text) : null;
        if (!compiled)
            return new Outcome(c, "LOUD", text);
        return text == c.Node ? null : new Outcome(c, "SILENT", $"engine={text} node={c.Node}");
    }

    [Fact]
    public async Task Rt135b_EveryDisagreementWithNodeAndTscIsAKnownLimit()
    {
        var cases = LoadCases();
        Assert.True(cases.Count >= 1000, "the fixture must hold at least 1000 programs");
        foreach (var id in RequiredCurated)
            Assert.True(cases.Any(c => c.Id == id), $"the repro row '{id}' is missing from cases.jsonl");
        var outcomes = new ConcurrentBag<Outcome>();
        await Parallel.ForEachAsync(cases, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) },
            async (c, _) =>
            {
                var (compiled, text) = await RunEngine(c.Source);
                var o = Compare(c, compiled, text);
                if (o != null) outcomes.Add(o);
            });

        var dump = Environment.GetEnvironmentVariable("RT135B_DUMP");
        if (!string.IsNullOrEmpty(dump))
            File.WriteAllLines(dump, outcomes.OrderBy(o => o.Case.Id, StringComparer.Ordinal)
                .Select(o => $"{o.Case.Id}\t{o.Kind}\t{o.Detail}\t{o.Case.Tags.Trim()}"));

        // The curated programs (x.*) are the reported shapes: all of them agree except the documented ones in KnownCurated.
        var curated = outcomes.Where(o => o.Case.Id.StartsWith("x.", StringComparison.Ordinal) && !KnownCurated.Contains(o.Case.Id))
            .Select(o => o.Case.Id).OrderBy(id => id, StringComparer.Ordinal).ToList();
        Assert.True(curated.Count == 0, "curated programs disagree with the oracle: " + string.Join(", ", curated));
        foreach (var id in KnownCurated)
            Assert.True(outcomes.Any(o => o.Case.Id == id), $"curated program '{id}' no longer disagrees: remove it from KnownCurated");

        var limits = LoadLimits();
        foreach (var l in limits.Where(l => l.Kind == "SILENT"))
            Assert.True(Regex.IsMatch(l.Rt, @"^RT-\d+[a-z]?$"), $"silent limit '{l.Class}' needs an RT number");

        // Every RT number cited by the table is a row of ROADMAP.md (open or closed).
        var roadmap = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ROADMAP.md"));
        foreach (var rt in limits.Select(l => l.Rt).Where(r => r != "-").Distinct())
            Assert.True(Regex.IsMatch(roadmap, @"^\| (\d+ \| )?" + Regex.Escape(rt) + @" \|", RegexOptions.Multiline),
                $"{rt} is cited by known-limits.tsv but has no row in ROADMAP.md");

        var problems = new StringBuilder();
        var used = new HashSet<string>();
        foreach (var o in outcomes.OrderBy(o => o.Case.Id, StringComparer.Ordinal))
        {
            var limit = limits.FirstOrDefault(l => l.Kind == o.Kind && l.Id.IsMatch(o.Case.Id) && l.Detail.IsMatch(o.Detail) && l.Tags.IsMatch(o.Case.Tags));
            if (limit == null) problems.AppendLine($"unlisted {o.Kind}: {o.Case.Id}: {Trim(o.Detail)}");
            else used.Add(limit.Class);
        }

        foreach (var l in limits.Where(l => !used.Contains(l.Class)))
            problems.AppendLine($"known limit '{l.Class}' no longer disagrees with the oracle: remove it");
        Assert.True(problems.Length == 0, problems.ToString());
    }

    private static string Trim(string s) => s.Length <= 200 ? s : s[..200];

    private const string Prelude = """
        function bigN(): number { return 4294967296; }
        function run<T>(f: () => T): T { return f(); }
        interface ShA { kind: string; area(): number }
        class SqA implements ShA { kind = "sq"; area(): number { return 4; } }
        function shv(): ShA { return { kind: "q", area: () => 3 }; }

        """;

    private static Task<string> Run(string source) => Rt08Harness.Run<string>(Prelude + source);

    [Fact]
    public async Task Rt135b_NumberUndefinedWithBigValue() => Assert.Equal("4294967297|1|6", await Run("""
        function f(v: number | undefined): string { return String((v ?? 0) + 1); }
        export function main(): string { return [f(bigN()), f(undefined), f(5)].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_UnionStringNumberDefault() => Assert.Equal("n6|z!|d!", await Run("""
        function f(v: string | number | undefined): string {
          const w = v ?? "d";
          return typeof w === "number" ? "n" + (w + 1) : w + "!";
        }
        export function main(): string { return [f(5), f("z"), f(undefined)].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_LiteralWidening() => Assert.Equal("4294967297", await Run("""
        function f(a: number | undefined): string { let w = a ?? 0; w = 4294967296; return String(w + 1); }
        export function main(): string { return f(undefined); }
        """));

    [Fact]
    public async Task Rt135b_GenericGuardKeepsTheNonNullLeftForAnUnresolvedParameter() => Assert.Equal("AB|X", await Run("""
        function f(v: string | undefined): string { return (v ?? run(() => "ab")).toUpperCase(); }
        export function main(): string { return [f(undefined), f("x")].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_GenericBodyDeclaredTypeParameterIsNotSilent() => Assert.Equal("-1|4294967297|other|n|nonstr|X", await Run("""
        function a<T>(x: number | undefined, d: T): string { const r = x ?? d; return typeof r === "number" ? String(r + 1) : "-1"; }
        function b<T>(x: number | undefined, d: T): string { const r = x ?? d; return typeof r === "number" ? "n" : "other"; }
        function c<T>(x: string | undefined, d: T): string { const r = x ?? d; return typeof r === "string" ? r.toUpperCase() : "nonstr"; }
        export function main(): string {
          return [a<string>(undefined, "abc"), a<string>(bigN(), "abc"), b<string>(undefined, "abc"), b<string>(1, "abc"), c<number>(undefined, 5), c<number>("x", 5)].join("|");
        }
        """));

    [Fact]
    public async Task Rt135b_ContextualArrayAndObject() => Assert.Equal("-4294967296|2|0|2", await Run("""
        function o(v: { a: number[]; b?: string } | undefined): string { const w = v ?? { a: [4294967296] }; return String(w.b ?? "-") + w.a[0]; }
        function d(a: number[] | undefined): string { return String((a ?? ["x", "y"]).length); }
        function e(a: bigint[] | undefined): string { return String((() => a ?? [1n, 2n])().length); }
        function g(a: number[] | undefined, c: boolean): string { const w = (c ? a : undefined) ?? []; let n = 0; for (const x of w) { n += x; } return String(n); }
        export function main(): string { return [o(undefined), d(undefined), g([1, 2], false), e(undefined)].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_NonNullableLeftKeepsLeft() => Assert.Equal("4294967297|1", await Run("""
        function f(n: number): string { return String((n ?? 0) + 1); }
        export function main(): string { return [f(bigN()), f(0)].join("|"); }
        """));

    [Fact]
    public void Rt135b_AssignmentChecksTheAssignedValue()
    {
        Assert.NotEmpty(Rt08Harness.Errors("function f(a: number | undefined): void { let w0: number | undefined = a; w0 ??= null; }"));
        Assert.Empty(Rt08Harness.Errors("function f(a: number | undefined): void { let w0: number | undefined = a; w0 ??= 4294967296; }"));
    }

    [Fact]
    public async Task Rt135b_CollectionAnyArgumentsAreAbsorbed() => Assert.Equal("1|2", await Run("""
        function f(m: Set<number> | undefined): string { const w = m ?? new Set(); w.add(1); return String(w.size); }
        export function main(): string { return [f(undefined), f(new Set<number>([5]))].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_InterfaceAndImplementingClassAreOneType() => Assert.Equal("SQ4|Q3|SQ4", await Run("""
        function f(s: ShA | undefined): string { const w = s ?? new SqA(); return w.kind.toUpperCase() + w.area(); }
        function g(s: SqA | undefined, sh: ShA): string { const w = s ?? sh; return w.kind.toUpperCase() + w.area(); }
        export function main(): string { return [f(undefined), f(shv()), g(new SqA(), shv())].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_SpreadOnlyLiteralIsNotRejected() => Assert.Equal("d4|m6", await Run("""
        interface Cfg { retries: number; name: string }
        const DEF: Cfg = { retries: 3, name: "d" };
        function f(a: Cfg | undefined): string { const w = a ?? { ...DEF }; return w.name + (w.retries + 1); }
        export function main(): string { return [f(undefined), f({ retries: 5, name: "m" })].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_InterfaceMethodAgainstArrowLiteral() => Assert.Equal("r1|q1", await Run("""
        interface Hd { name: string; run(x: number): string }
        function f(a: Hd | undefined): string { const h = a ?? { name: "d", run: (x: number) => "r" + x }; return h.run(1); }
        export function main(): string { return [f(undefined), f({ name: "q", run: (x: number) => "q" + x })].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_TypeofNarrowsAUnionWithATypeParameter() => Assert.Equal("5|t", await Run("""
        function f<T>(x: number | T): string { return typeof x === "number" ? String(x + 1) : "t"; }
        export function main(): string { return [f<string>(4), f<string>("s")].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_TypeofOnLiteralUnionWithATypeParameterKeepsTheFullWidth() => Assert.Equal("true|false|false;false|true|true;tr|tr|tr;true|false|false", await Run("""
        function eq<T>(x: 0 | T): string { if (typeof x === "number") { return String(x === 0); } return "T"; }
        function ne<T>(x: 0 | T): string { if (typeof x === "number") { return String(x !== 0); } return "T"; }
        function tr<T>(x: 0 | T): string { if (typeof x === "number") { return x ? "tr" : "fa"; } return "T"; }
        function neg<T>(x: 0 | T): string { if (typeof x !== "number") { return "T"; } return String(x === 0); }
        export function main(): string {
          return [[eq<number>(0), eq<number>(0.5), eq<number>(bigN())].join("|"), [ne<number>(0), ne<number>(0.5), ne<number>(bigN())].join("|"),
                  [tr<number>(1), tr<number>(0.5), tr<number>(bigN())].join("|"), [neg<number>(0), neg<number>(0.5), neg<number>(bigN())].join("|")].join(";");
        }
        """));

    [Fact]
    public void Rt135b_ArithmeticOnALiteralUnionWithATypeParameterIsRejectedNotTruncated()
    {
        Assert.NotEmpty(Rt08Harness.Errors("function f<T>(x: 1 | T): string { if (typeof x === \"number\") { return String(x + 1); } return \"T\"; }"));
        Assert.NotEmpty(Rt08Harness.Errors("function f<T>(x: 1 | T): number { return typeof x === \"number\" ? x * 100000 : -1; }"));
    }

    [Fact]
    public async Task Rt135b_TypeofOnNumberOrTypeParameterStillNarrows() => Assert.Equal("429496729600000|T|ab!|T", await Run("""
        function n<T>(x: number | T): string { if (typeof x === "number") { return String(x * 100000); } return "T"; }
        function s<T>(x: string | T): string { if (typeof x === "string") { return x + "!"; } return "T"; }
        export function main(): string { return [n<number>(bigN()), n<string>("a"), s<string>("ab"), s<number>(1)].join("|"); }
        """));
}
