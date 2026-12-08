using System.Text.Json;
using Xunit;

namespace TypeSharp.Tests.Differential;

// RT-135c1: the tamper battery. Every test builds a small synthetic fixture (or takes the real data files), applies ONE
// mutation in memory and asserts the exact check that must fail: the gates are tested, not just assumed. None of these
// tests starts the engine, node or tsc.
public sealed class DifferentialTamperTests
{
    private const string RoadmapOpen = "| ID | P |\n| --- | --- |\n| RT-77 | Alta | any |\n| RT-96 | Alta | strings |\n| RT-145 | Media | members |\n| RT-153 | Media | instanceof |\n";

    private const string Doc = "## Otro\n\n`mentioned-elsewhere`\n\n## Límites por diseño\n\n* `lenient-index`: text\n\n## Final\n\n`outside-after`\n";

    private sealed record Row(string Id, string Tags, bool Tsc, string Node, string Body);

    private static Row R(string id, string tags = "", bool tsc = true, string node = "5", string body = "") =>
        new(id, tags, tsc, node, body.Length > 0 ? body : $"export function main(): string {{ return \"{id}\"; }}");

    private static string RawCases(IEnumerable<Row> rows)
    {
        var lines = new List<string> { JsonSerializer.Serialize(new { header = true, typescript = "5.9.3", node = "v26.13.1", generator = "t", prelude = "" }) };
        lines.AddRange(rows.Select(r => JsonSerializer.Serialize(new { id = r.Id, body = r.Body, tsc = r.Tsc ? "" : "TS2322", node = r.Node, tags = r.Tags.Split(' ', StringSplitOptions.RemoveEmptyEntries) })));
        return string.Join("\n", lines) + "\n";
    }

    private static Manifest ManifestFor(string raw)
    {
        var (header, cases) = DifferentialLogic.ParseCases(raw);
        var m = new Manifest
        {
            Name = "T", Rt = "RT-1", Oracle = new Oracle { Typescript = header.Typescript, NodeMajor = 26 },
            GroupBy = new GroupBy { TagPrefix = "l:", Curated = "x." }, Cases = cases.Count, CasesSha256 = DifferentialLogic.Sha256Lf(raw),
        };
        (m.DuplicateBodyGroups, m.ExactDuplicateGroups) = DifferentialLogic.DuplicateCounts(cases);
        foreach (var (g, n) in DifferentialLogic.GroupSizes(cases, m)) m.GroupMinCases[g] = n;
        return m;
    }

    private static string L(string name, string kind, string rt, string id = ".", string detail = ".*", string tags = ".*", string flags = "") =>
        string.Join('\t', name, kind, rt, "reason", id, detail, tags, flags);

    private static List<Limit> Limits(params string[] rows)
    {
        var (limits, problems) = DifferentialLogic.ParseLimits(rows);
        Assert.Empty(problems);
        return limits;
    }

    private static EngineResult Ok(string text) => new(true, text);

    private static EngineResult Rejects() => new(false, "error: boom");

    private static (List<Case> Cases, Manifest M) Fixture(params Row[] rows)
    {
        var raw = RawCases(rows);
        return (DifferentialLogic.ParseCases(raw).Cases, ManifestFor(raw));
    }

    private static List<LedgerRow> LedgerOf(List<Case> cases, List<Limit> limits, Func<Case, EngineResult> result) =>
        DifferentialLogic.BuildLedger(DifferentialLogic.Outcomes(cases, result), limits);

    private static readonly string AnyArithmetic = L("any-arithmetic", "SILENT", "RT-77", tags: @".* (wAny)\x20");
    private static readonly string MemberOnUnion = L("member-on-union", "LOUD", "RT-145", detail: "No member", flags: "catchall");

    // 1. The node output of an agreeing accepted row is altered: the old test claimed it silently by tag (155 of 1348 rows
    //    of NullishJoin); only the ledger sees a new id.
    [Fact]
    public void NodeOutputAltered_IsAbsorbedByAWideSilentClassButTheLedgerSeesIt()
    {
        var limits = Limits(AnyArithmetic);
        var (cases, m) = Fixture(R("a.1", " wAny l:any", node: "5"));
        Func<Case, EngineResult> engine = _ => Ok("5");
        var baseline = LedgerOf(cases, limits, engine);
        Assert.Empty(baseline);

        var tampered = Fixture(R("a.1", " wAny l:any", node: "6")).Cases;
        Assert.Empty(DifferentialLogic.GroupProblems(tampered, engine, limits, m));
        var diff = DifferentialLogic.DiffLedger(baseline, LedgerOf(tampered, limits, engine));
        Assert.Equal(new[] { "newly disagreeing" }, diff.Keys);
        Assert.Contains("a.1", diff["newly disagreeing"][0]);
    }

    // 2. tsc flipped rejected -> accepted on a row the engine also rejects: an existing LOUD class absorbs it (232 of 308
    //    rows of NullishJoin); the ledger does not.
    [Fact]
    public void TscFlippedToAccepted_IsAbsorbedByALoudClassButTheLedgerSeesIt()
    {
        var limits = Limits(MemberOnUnion);
        var (cases, m) = Fixture(R("a.1", "l:a", tsc: false, node: ""));
        Func<Case, EngineResult> engine = _ => new EngineResult(false, "No member 'x' on type");
        var baseline = LedgerOf(cases, limits, engine);
        Assert.Empty(baseline);

        var tampered = Fixture(R("a.1", "l:a", tsc: true, node: "5")).Cases;
        Assert.Empty(DifferentialLogic.GroupProblems(tampered, engine, limits, m));
        Assert.Equal(new[] { "newly disagreeing" }, DifferentialLogic.DiffLedger(baseline, LedgerOf(tampered, limits, engine)).Keys);
    }

    // 3. tsc flipped accepted -> rejected on a row the engine also rejects: the row now agrees; the ledger reports it
    //    ("now agreeing") and the class that only claimed it goes stale.
    [Fact]
    public void TscFlippedToRejected_IsNowAgreeingInTheLedgerAndStalesTheClass()
    {
        var limits = Limits(MemberOnUnion);
        var (cases, m) = Fixture(R("a.1", "l:a"));
        Func<Case, EngineResult> engine = _ => new EngineResult(false, "No member 'x' on type");
        var baseline = LedgerOf(cases, limits, engine);
        Assert.Single(baseline);

        var tampered = Fixture(R("a.1", "l:a", tsc: false, node: "")).Cases;
        Assert.Equal(new[] { "now agreeing (fixed or row removed)" }, DifferentialLogic.DiffLedger(baseline, LedgerOf(tampered, limits, engine)).Keys);
        Assert.Contains(DifferentialLogic.ClassUsageProblems(DifferentialLogic.Outcomes(tampered, engine), limits, m), p => p.StartsWith("stale class 'member-on-union'"));
    }

    // 4. An agreeing row is deleted from cases.jsonl (1656 of 2564 rows of NullishJoin agree: no outcome, no ledger row).
    [Fact]
    public void DeletedAgreeingRow_TripsTheCountAndTheDigest()
    {
        var rows = new[] { R("a.1", "l:a"), R("a.2", "l:a"), R("a.3", "l:a") };
        var raw = RawCases(rows);
        var m = ManifestFor(raw);
        var (header, cases) = DifferentialLogic.ParseCases(raw);
        Assert.Empty(DifferentialLogic.ValidateCases(raw, header, cases, m));

        var lines = raw.Split('\n').ToList();
        lines.RemoveAt(2);
        var cut = string.Join("\n", lines);
        var (h2, c2) = DifferentialLogic.ParseCases(cut);
        var problems = DifferentialLogic.ValidateCases(cut, h2, c2, m);
        Assert.Contains(problems, p => p.Contains("holds 2 programs but fixture.json says 3"));
        Assert.Contains(problems, p => p.Contains("SHA-256"));
        Assert.Contains(problems, p => p.Contains("group 'l:a' has 2 programs"));
    }

    [Fact]
    public void ChangedByteInCases_TripsTheDigestOnly()
    {
        var raw = RawCases(new[] { R("a.1", "l:a") });
        var m = ManifestFor(raw);
        var tampered = raw.Replace("\"node\":\"5\"", "\"node\":\"6\"");
        var (h, c) = DifferentialLogic.ParseCases(tampered);
        var problems = DifferentialLogic.ValidateCases(tampered, h, c, m);
        Assert.Single(problems);
        Assert.Contains("SHA-256", problems[0]);
    }

    [Fact]
    public void DigestIgnoresLineEndings()
    {
        var raw = RawCases(new[] { R("a.1", "l:a") });
        Assert.Equal(DifferentialLogic.Sha256Lf(raw), DifferentialLogic.Sha256Lf(raw.Replace("\n", "\r\n")));
    }

    [Fact]
    public void RequiredCuratedRowDeleted_Fails()
    {
        var raw = RawCases(new[] { R("x.repro", "") });
        var m = ManifestFor(raw);
        m.RequiredCurated.Add("x.repro");
        var (h, c) = DifferentialLogic.ParseCases(raw);
        Assert.Empty(DifferentialLogic.ValidateCases(raw, h, c, m));
        m.RequiredCurated.Add("x.missing");
        Assert.Contains(DifferentialLogic.ValidateCases(raw, h, c, m), p => p.Contains("'x.missing' is missing"));
    }

    // 5. RT-96 relabelled to RT-77 (both open): the open-row rule cannot see it, the ledger carries the RT of the first class.
    [Fact]
    public void RtRelabelledToAnotherOpenRt_IsVisibleInTheLedger()
    {
        var strings = L("string-conversion", "SILENT", "RT-96", detail: "TypeSharp");
        var (cases, m) = Fixture(R("a.1", "l:a", node: "1,2"));
        Func<Case, EngineResult> engine = _ => Ok("TypeSharp.VM.Memory.TsArray");
        var before = Limits(strings);
        var after = Limits(strings.Replace("RT-96", "RT-77"));
        Assert.Empty(DifferentialLogic.ValidateLimits(after, RoadmapOpen, Doc, m, cases));
        var diff = DifferentialLogic.DiffLedger(LedgerOf(cases, before, engine), LedgerOf(cases, after, engine));
        Assert.Equal(new[] { "RT of the first class changed" }, diff.Keys);
    }

    [Fact]
    public void UnknownClosedOrDeletedRt_FailsLimitsData()
    {
        var (cases, m) = Fixture(R("a.1", "l:a"));
        var rt9999 = Limits(L("c", "SILENT", "RT-9999"));
        Assert.Contains(DifferentialLogic.ValidateLimits(rt9999, RoadmapOpen, Doc, m, cases), p => p.Contains("RT-9999") && p.Contains("OPEN row"));
        var deleted = Limits(L("c", "SILENT", "RT-96"));
        Assert.Contains(DifferentialLogic.ValidateLimits(deleted, RoadmapOpen.Replace("| RT-96 | Alta | strings |\n", ""), Doc, m, cases), p => p.Contains("RT-96"));
        var closed = RoadmapOpen.Replace("| RT-96 | Alta | strings |", "| 112 | RT-96 | **Cerrado** |");
        Assert.Contains(DifferentialLogic.ValidateLimits(deleted, closed, Doc, m, cases), p => p.Contains("RT-96"));
        Assert.Empty(DifferentialLogic.ValidateLimits(deleted, RoadmapOpen, Doc, m, cases));
    }

    // 6. A class regex is broadened: the outcome stays claimed by the same first class, but the secondary set changes.
    [Fact]
    public void BroadenedRegex_ChangesTheSecondaryClassSet()
    {
        var narrow = Limits(L("a", "LOUD", "RT-145", id: @"\.x$"), L("b", "LOUD", "RT-153", id: @"\.(y|z)$"));
        var broad = Limits(L("a", "LOUD", "RT-145", id: @"\.x$"), L("b", "LOUD", "RT-153", id: @"\."));
        var (cases, _) = Fixture(R("p.x", "l:p"));
        Func<Case, EngineResult> engine = _ => Rejects();
        var diff = DifferentialLogic.DiffLedger(LedgerOf(cases, narrow, engine), LedgerOf(cases, broad, engine));
        Assert.Equal(new[] { "secondary class set changed" }, diff.Keys);
    }

    // 7. The first class is dropped (its RT fixed): the outcome falls into the next class; the old test stayed green.
    [Fact]
    public void FirstClassDropped_IsMovedToAnotherFirstClass()
    {
        var both = Limits(L("a", "LOUD", "RT-145", detail: "No member"), L("b", "LOUD", "RT-153", detail: "No member"));
        var onlyB = Limits(L("b", "LOUD", "RT-153", detail: "No member"));
        var (cases, _) = Fixture(R("p.x", "l:p"));
        Func<Case, EngineResult> engine = _ => new EngineResult(false, "No member 'q'");
        var diff = DifferentialLogic.DiffLedger(LedgerOf(cases, both, engine), LedgerOf(cases, onlyB, engine));
        Assert.Equal(new[] { "moved to another first class" }, diff.Keys);
    }

    // 8. Kind relabelled LOUD -> SILENT (or LENIENT -> LOUD): the outcome is unlisted and the class is stale.
    [Fact]
    public void KindRelabelled_LeavesTheOutcomeUnlistedAndTheClassStale()
    {
        var (cases, m) = Fixture(R("a.1", "l:a"));
        Func<Case, EngineResult> engine = _ => new EngineResult(false, "No member 'x' on type");
        var good = Limits(MemberOnUnion);
        Assert.Empty(DifferentialLogic.GroupProblems(cases, engine, good, m));
        var bad = Limits(MemberOnUnion.Replace("\tLOUD\t", "\tSILENT\t"));
        Assert.Contains(DifferentialLogic.GroupProblems(cases, engine, bad, m), p => p.StartsWith("unlisted LOUD: a.1"));
        Assert.Contains(DifferentialLogic.ClassUsageProblems(DifferentialLogic.Outcomes(cases, engine), bad, m), p => p.StartsWith("stale class"));
        var lenient = Limits(L("l", "LENIENT", "RT-145"));
        Assert.Contains(DifferentialLogic.GroupProblems(cases, engine, lenient, m), p => p.StartsWith("unlisted LOUD"));
    }

    // 9. The ratchet counts OUTCOMES: a class without an RT row cannot grow, and a new one is refused.
    [Fact]
    public void UntrackedClass_IsCappedByItsOutcomeCeiling()
    {
        var limits = Limits(L("loose", "LOUD", "-", detail: "No member"));
        var (cases, m) = Fixture(R("a.1", "l:a"), R("a.2", "l:a"));
        Func<Case, EngineResult> engine = _ => new EngineResult(false, "No member 'x'");
        var outcomes = DifferentialLogic.Outcomes(cases, engine);
        Assert.Contains(DifferentialLogic.ValidateLimits(limits, RoadmapOpen, Doc, m, cases), p => p.Contains("'loose'") && p.Contains("not listed in fixture.json untracked"));
        m.Untracked["loose"] = 2;
        Assert.Empty(DifferentialLogic.ValidateLimits(limits, RoadmapOpen, Doc, m, cases));
        Assert.Empty(DifferentialLogic.ClassUsageProblems(outcomes, limits, m));
        m.Untracked["loose"] = 1;
        Assert.Contains(DifferentialLogic.ClassUsageProblems(outcomes, limits, m), p => p.Contains("first-claims 2 outcomes, its ceiling in fixture.json is 1"));
        var tracked = Limits(L("loose", "LOUD", "RT-145", detail: "No member"));
        Assert.Contains(DifferentialLogic.ValidateLimits(tracked, RoadmapOpen, Doc, m, cases), p => p.Contains("remove it from untracked"));
    }

    [Fact]
    public void LenientClass_NeedsAnRtRowOrByDesignDocumentedInTheDoc()
    {
        var (cases, m) = Fixture(R("a.1", "l:a"));
        var bare = Limits(L("lenient-index", "LENIENT", "-"));
        Assert.Contains(DifferentialLogic.ValidateLimits(bare, RoadmapOpen, Doc, m, cases), p => p.Contains("or mark it by-design"));
        var byDesign = Limits(L("lenient-index", "LENIENT", "-", flags: "by-design"));
        Assert.Empty(DifferentialLogic.ValidateLimits(byDesign, RoadmapOpen, Doc, m, cases));
        Assert.Contains(DifferentialLogic.ValidateLimits(byDesign, RoadmapOpen, "nothing", m, cases), p => p.Contains("not documented"));
        foreach (var outside in new[] { "mentioned-elsewhere", "outside-after" })
        {
            var elsewhere = Limits(L(outside, "LENIENT", "-", flags: "by-design"));
            Assert.Contains(DifferentialLogic.ValidateLimits(elsewhere, RoadmapOpen, Doc, m, cases), p => p.Contains("not documented in the section"));
        }

        var loud = Limits(L("x", "LOUD", "-", flags: "by-design"));
        Assert.Contains(DifferentialLogic.ValidateLimits(loud, RoadmapOpen, Doc, m, cases), p => p.Contains("only LENIENT"));
    }

    // 10. Structural problems of the table itself.
    [Fact]
    public void BrokenLimitsTable_IsRejected()
    {
        var (cases, m) = Fixture(R("a.1", " wAny l:a"));
        var dup = Limits(L("c", "SILENT", "RT-77"), L("c", "SILENT", "RT-96"));
        Assert.Contains(DifferentialLogic.ValidateLimits(dup, RoadmapOpen, Doc, m, cases), p => p.Contains("defined 2 times"));
        var (_, bad) = DifferentialLogic.ParseLimits(new[] { L("c", "SILENT", "RT-77", id: "(") });
        Assert.Contains(bad, p => p.Contains("does not compile"));
        var (_, kind) = DifferentialLogic.ParseLimits(new[] { L("c", "LOUDISH", "RT-77") });
        Assert.Contains(kind, p => p.Contains("unknown kind"));
        var (_, flag) = DifferentialLogic.ParseLimits(new[] { L("c", "SILENT", "RT-77", flags: "whatever") });
        Assert.Contains(flag, p => p.Contains("unknown flag"));
        var silentDash = Limits(L("c", "SILENT", "-"));
        Assert.Contains(DifferentialLogic.ValidateLimits(silentDash, RoadmapOpen, Doc, m, cases), p => p.Contains("needs an open RT number"));
        var tag = Limits(L("c", "SILENT", "RT-77", tags: @".* (noSuchTag|wAny)\x20"));
        Assert.Contains(DifferentialLogic.ValidateLimits(tag, RoadmapOpen, Doc, m, cases), p => p.Contains("'noSuchTag' of its tags regex occurs in no case"));
        var nomatch = Limits(L("c", "SILENT", "RT-77", id: "^zzz$"));
        Assert.Contains(DifferentialLogic.ValidateLimits(nomatch, RoadmapOpen, Doc, m, cases), p => p.Contains("match no case"));
    }

    [Fact]
    public void ShadowedAndStaleClasses_AreReportedApart()
    {
        var (cases, m) = Fixture(R("a.1", "l:a"));
        Func<Case, EngineResult> engine = _ => new EngineResult(false, "No member 'x'");
        var limits = Limits(L("first", "LOUD", "RT-145", detail: "No member"), L("second", "LOUD", "RT-153", detail: "No member"), L("never", "LOUD", "RT-153", detail: "zzz"));
        var problems = DifferentialLogic.ClassUsageProblems(DifferentialLogic.Outcomes(cases, engine), limits, m);
        Assert.Contains(problems, p => p.StartsWith("shadowed class 'second'"));
        Assert.Contains(problems, p => p.StartsWith("stale class 'never'"));
        Assert.DoesNotContain(problems, p => p.Contains("'first'"));
    }

    // 11. claims.tsv edited by hand: a row removed, added or moved.
    [Fact]
    public void LedgerFileEdits_AreReportedInTheirBucket()
    {
        var limits = Limits(L("a", "LOUD", "RT-145", detail: "No member"), L("b", "LOUD", "RT-153", detail: "No member"));
        var (cases, _) = Fixture(R("p.1", "l:p"), R("p.2", "l:p"));
        Func<Case, EngineResult> engine = _ => new EngineResult(false, "No member 'q'");
        var actual = LedgerOf(cases, limits, engine);
        var text = DifferentialLogic.LedgerText("T", actual);
        Assert.Empty(DifferentialLogic.DiffLedger(DifferentialLogic.ParseLedger(text), actual));

        var removed = DifferentialLogic.ParseLedger(text.Replace(actual[0].ToLine() + "\n", ""));
        Assert.Equal(new[] { "newly disagreeing" }, DifferentialLogic.DiffLedger(removed, actual).Keys);
        var added = DifferentialLogic.ParseLedger(text + "p.3\tLOUD\ta*\tRT-145\t-\n");
        Assert.Equal(new[] { "now agreeing (fixed or row removed)" }, DifferentialLogic.DiffLedger(added, actual).Keys);
        var moved = DifferentialLogic.ParseLedger(text.Replace("a*|b", "a|b*").Replace("\tRT-145\t", "\tRT-153\t"));
        Assert.Equal(new[] { "moved to another first class" }, DifferentialLogic.DiffLedger(moved, actual).Keys);
    }

    [Fact]
    public void SilentOutputChange_IsVisibleThroughTheNormalisedHash()
    {
        var limits = Limits(L("s", "SILENT", "RT-96"));
        var (cases, _) = Fixture(R("a.1", "l:a", node: "1,2"));
        var one = LedgerOf(cases, limits, _ => Ok("TypeSharp.VM.Memory.TsArray"));
        var renamed = LedgerOf(cases, limits, _ => Ok("TypeSharp.Runtime.Other.TsList"));
        var other = LedgerOf(cases, limits, _ => Ok("something else"));
        Assert.Empty(DifferentialLogic.DiffLedger(one, renamed));
        Assert.Equal(new[] { "SILENT output changed" }, DifferentialLogic.DiffLedger(one, other).Keys);
    }

    // 12. The groups must partition the cases.
    [Fact]
    public void CaseWithoutAGroupOrWithTwo_IsReported()
    {
        var raw = RawCases(new[] { R("a.1", "l:a"), R("a.2", ""), R("a.3", "l:a l:b") });
        var (h, c) = DifferentialLogic.ParseCases(raw);
        var m = ManifestFor(raw);
        var problems = DifferentialLogic.ValidateCases(raw, h, c, m);
        Assert.Contains(problems, p => p.Contains("'a.2' belongs to no group"));
        Assert.Contains(problems, p => p.Contains("'a.3' belongs to no group"));
    }

    // 13. Dedup key = body + axis tags.
    [Fact]
    public void DuplicateBodies_AreCountedByBodyAndByBodyPlusTags()
    {
        var raw = RawCases(new[] { R("a.1", "l:a p:x", body: "same"), R("a.2", "l:a p:y", body: "same"), R("a.3", "l:a p:y", body: "same"), R("a.4", "l:a", body: "other") });
        var (_, cases) = DifferentialLogic.ParseCases(raw);
        Assert.Equal((1, 1), DifferentialLogic.DuplicateCounts(cases));
        Assert.Equal((1, 0), DifferentialLogic.DuplicateCounts(cases.Take(2)));
    }

    [Fact]
    public void OraclePinMismatch_IsReported()
    {
        var raw = RawCases(new[] { R("a.1", "l:a") });
        var m = ManifestFor(raw);
        m.Oracle.Typescript = "5.9.4";
        m.Oracle.NodeMajor = 24;
        var (h, c) = DifferentialLogic.ParseCases(raw);
        var problems = DifferentialLogic.ValidateCases(raw, h, c, m);
        Assert.Contains(problems, p => p.Contains("typescript is 5.9.3"));
        Assert.Contains(problems, p => p.Contains("pins major 24"));
    }

    [Fact]
    public void CrossFixture_DifferentRtForTheSameClass_IsReported()
    {
        var a = Limits(L("typeof-dead-guard", "LOUD", "-"));
        var b = Limits(L("typeof-dead-guard", "LOUD", "RT-148"));
        var problems = DifferentialLogic.CrossFixture(new (string, IReadOnlyList<Limit>)[] { ("A", a), ("B", b) });
        Assert.Contains(problems, p => p.Contains("typeof-dead-guard") && p.Contains("A=-") && p.Contains("B=RT-148"));
        Assert.Empty(DifferentialLogic.CrossFixture(new (string, IReadOnlyList<Limit>)[] { ("A", b), ("B", b) }));
    }

    [Fact]
    public void EngineTimeout_IsAFailureNoClassCanClaim()
    {
        var (cases, m) = Fixture(R("a.1", "l:a"));
        var limits = Limits(L("any", "LOUD", "RT-145"), L("anyS", "SILENT", "RT-77"), L("anyL", "LENIENT", "RT-145"));
        var problems = DifferentialLogic.GroupProblems(cases, _ => new EngineResult(false, "engine did not finish within 30s", TimedOut: true), limits, m);
        Assert.Contains(problems, p => p.StartsWith("unlisted TIMEOUT: a.1"));
    }

    // 14. The same tampers on the REAL data files of the repository.
    [Theory]
    [MemberData(nameof(RealFixtures))]
    public void RealData_IsValidAndTamperedCopiesAreNot(string name)
    {
        var f = DifferentialFixture.Get(name);
        var roadmap = DifferentialFixture.Roadmap;
        var doc = DifferentialFixture.Doc;
        Assert.Empty(f.LimitProblems);
        Assert.Empty(DifferentialLogic.ValidateLimits(f.Limits, roadmap, doc, f.Manifest, f.Cases));
        Assert.Empty(DifferentialLogic.ValidateCases(f.RawCases, f.Header, f.Cases, f.Manifest));

        var cited = f.Limits.Where(l => l.Rt != "-").Select(l => l.Rt).Distinct().ToList();
        Assert.NotEmpty(cited);
        var rt = cited[0];
        Assert.Contains(DifferentialLogic.ValidateLimits(f.Limits, roadmap.Replace("| " + rt + " |", "| 1 | " + rt + " |"), doc, f.Manifest, f.Cases), p => p.Contains(rt));
        var (relabelled, _) = DifferentialLogic.ParseLimits(f.LimitsText.Select(l => l.Replace("\t" + rt + "\t", "\tRT-9999\t")));
        Assert.Contains(DifferentialLogic.ValidateLimits(relabelled, roadmap, doc, f.Manifest, f.Cases), p => p.Contains("RT-9999"));
        // A LOUD class that loses its RT needs an `untracked` ceiling: the first such class of the fixture stands for all.
        var victim = f.Limits.First(l => l.Kind == "LOUD" && l.Rt != "-");
        var (untracked, _) = DifferentialLogic.ParseLimits(f.LimitsText.Select(l => l.StartsWith(victim.Class + "\t") ? l.Replace("\t" + victim.Rt + "\t", "\t-\t") : l));
        Assert.Contains(DifferentialLogic.ValidateLimits(untracked, roadmap, doc, f.Manifest, f.Cases), p => p.Contains("'" + victim.Class + "'") && p.Contains("no RT row"));

        var lines = f.RawCases.Split('\n').ToList();
        lines.RemoveAt(lines.Count / 2);
        var cut = string.Join("\n", lines);
        var (h, c) = DifferentialLogic.ParseCases(cut);
        Assert.Contains(DifferentialLogic.ValidateCases(cut, h, c, f.Manifest), p => p.Contains("SHA-256"));
    }

    public static IEnumerable<object[]> RealFixtures() => DifferentialFixture.Names().Select(n => new object[] { n });
}
