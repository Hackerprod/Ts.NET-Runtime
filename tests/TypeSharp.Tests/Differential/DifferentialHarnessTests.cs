using System.Text;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace TypeSharp.Tests.Differential;

// RT-135c1: one xUnit harness for every differential fixture (Fixtures/<Name>/fixture.json + cases.jsonl +
// known-limits.tsv + claims.tsv). The engine-free tests (LimitsData, CasesData, CrossFixture) finish in milliseconds and
// run before the engine pass in a failing build; Group runs only the programs of one left-type group.
// See docs/differential-tests.md.
public sealed class DifferentialHarnessTests
{
    private readonly ITestOutputHelper output;

    public DifferentialHarnessTests(ITestOutputHelper output) => this.output = output;

    public static IEnumerable<object[]> Fixtures() => DifferentialFixture.Names().Select(n => new object[] { n });

    public static IEnumerable<object[]> Groups()
    {
        foreach (var name in DifferentialFixture.Names())
        {
            var f = DifferentialFixture.Get(name);
            foreach (var g in DifferentialLogic.GroupSizes(f.Cases, f.Manifest).Keys.OrderBy(g => g, StringComparer.Ordinal))
                yield return new object[] { name, g };
        }
    }

    private static void Check(IEnumerable<string> problems, string title)
    {
        var list = problems.ToList();
        Assert.True(list.Count == 0, title + Environment.NewLine + string.Join(Environment.NewLine, list));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Fixture_CasesData(string fixture)
    {
        var f = DifferentialFixture.Get(fixture);
        Check(DifferentialLogic.ValidateCases(f.RawCases, f.Header, f.Cases, f.Manifest), $"{fixture}: cases.jsonl does not match fixture.json");
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Fixture_LimitsData(string fixture)
    {
        var f = DifferentialFixture.Get(fixture);
        Check(f.LimitProblems.Concat(DifferentialLogic.ValidateLimits(f.Limits, DifferentialFixture.Roadmap, DifferentialFixture.Doc, f.Manifest, f.Cases)),
            $"{fixture}: known-limits.tsv is not valid");
    }

    [Fact]
    public void CrossFixture_SameClassSameRt()
    {
        var all = DifferentialFixture.Names().Select(n => (n, (IReadOnlyList<Limit>)DifferentialFixture.Get(n).Limits));
        Check(DifferentialLogic.CrossFixture(all), "the same class name must carry the same RT in every fixture");
    }

    [Fact]
    public void TestProjectDoesNotReferenceTools()
    {
        var root = DifferentialFixture.FindSourceRoot();
        if (root == null) { output.WriteLine("skipped: source tree not found next to the test output"); return; }
        var csproj = File.ReadAllText(Path.Combine(root, "tests", "TypeSharp.Tests", "TypeSharp.Tests.csproj"));
        Assert.DoesNotContain("tools", csproj.Replace("\\", "/"), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [MemberData(nameof(Groups))]
    public async Task Group(string fixture, string group)
    {
        var f = DifferentialFixture.Get(fixture);
        var cases = f.Cases.Where(c => DifferentialLogic.GroupOf(c, f.Manifest) == group).ToList();
        Assert.NotEmpty(cases);
        var result = await f.RunAsync(cases);
        Check(DifferentialLogic.GroupProblems(cases, result, f.Limits, f.Manifest), $"{fixture} group {group}: disagreements outside known-limits.tsv");
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task Fixture_NoStaleClass(string fixture)
    {
        var f = DifferentialFixture.Get(fixture);
        var result = await f.RunAsync(f.Cases);
        var outcomes = DifferentialLogic.Outcomes(f.Cases, result);
        Check(DifferentialLogic.ClassUsageProblems(outcomes, f.Limits, f.Manifest), $"{fixture}: classes of known-limits.tsv");
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task Fixture_Ledger(string fixture)
    {
        var f = DifferentialFixture.Get(fixture);
        var result = await f.RunAsync(f.Cases);
        var outcomes = DifferentialLogic.Outcomes(f.Cases, result);
        Assert.Equal(f.Cases.Count, f.Cases.Count(c => result(c) != null));

        if (DifferentialEnvironment.Dump is { Length: > 0 } dump)
        {
            Directory.CreateDirectory(dump);
            File.WriteAllLines(Path.Combine(dump, fixture + ".dump.tsv"), outcomes.Select(o => $"{o.Case.Id}\t{o.Kind}\t{o.Detail}\t{o.Case.TagString.Trim()}"));
        }

        var actual = DifferentialLogic.BuildLedger(outcomes, f.Limits);
        if (DifferentialEnvironment.Report is { Length: > 0 } report)
        {
            Directory.CreateDirectory(report);
            File.WriteAllText(Path.Combine(report, fixture + ".report.md"),
                DifferentialLogic.Report(fixture, f.Manifest, f.Header, f.Cases, outcomes, f.Limits, DifferentialFixture.Roadmap));
        }

        if (DifferentialEnvironment.Update)
        {
            Assert.True(Environment.GetEnvironmentVariable("CI") == null, "RT_DIFF_UPDATE is refused when CI is set");
            var root = DifferentialFixture.FindSourceRoot() ?? throw new InvalidOperationException("source tree (TypeSharp.sln) not found");
            var dir = Path.Combine(root, "tests", "TypeSharp.Tests", "Fixtures", fixture);
            File.WriteAllText(Path.Combine(dir, "claims.tsv"), DifferentialLogic.LedgerText(fixture, actual), new UTF8Encoding(false));
            var m = f.Manifest;
            m.Cases = f.Cases.Count;
            m.CasesSha256 = DifferentialLogic.Sha256Lf(f.RawCases);
            (m.DuplicateBodyGroups, m.ExactDuplicateGroups) = DifferentialLogic.DuplicateCounts(f.Cases);
            foreach (var (g, n) in DifferentialLogic.GroupSizes(f.Cases, m)) m.GroupMinCases[g] = n;
            File.WriteAllText(Path.Combine(dir, "fixture.json"), DifferentialFixture.SerializeManifest(m), new UTF8Encoding(false));
            output.WriteLine($"updated claims.tsv ({actual.Count} rows) and fixture.json of {fixture}: review the git diff");
            return;
        }

        var diff = DifferentialLogic.DiffLedger(DifferentialLogic.ParseLedger(f.ClaimsText), actual);
        Assert.True(diff.Count == 0, $"{fixture}: claims.tsv differs from the engine results (RT_DIFF_UPDATE=1 rewrites it; review the diff)" + Environment.NewLine + DifferentialLogic.FormatBuckets(diff));
    }

    // A sweep (a full product that is not checked in) against the limits of one fixture. Skipped, visibly, without data:
    // xunit 2.9.3 has no Theory(SkipTestWithoutData) and no Assert.Skip.
    [Fact]
    public async Task Sweep_ExternalCases()
    {
        var path = Environment.GetEnvironmentVariable("RT_DIFF_CASES");
        if (string.IsNullOrEmpty(path))
        {
            output.WriteLine("SKIPPED: RT_DIFF_CASES is not set (a sweep runs a cases.jsonl against the limits of RT_DIFF_FIXTURE)");
            return;
        }

        var f = DifferentialFixture.Get(Environment.GetEnvironmentVariable("RT_DIFF_FIXTURE") is { Length: > 0 } n ? n : "NullishJoin");
        var (_, cases) = DifferentialLogic.ParseCases(File.ReadAllText(path));
        var results = new Dictionary<string, EngineResult>(StringComparer.Ordinal);
        foreach (var chunk in cases.Chunk(500))
        {
            var done = await Task.WhenAll(chunk.Select(async c => (c, r: await DifferentialEngine.RunAsync(c.Source))));
            foreach (var (c, r) in done) results[c.Id] = r;
        }

        var unlisted = DifferentialLogic.Outcomes(cases, c => results[c.Id]).Where(o => DifferentialLogic.Claimants(o, f.Limits).Count == 0).ToList();
        foreach (var o in unlisted.Take(60)) output.WriteLine($"unlisted {o.Kind}: {o.Case.Id}: {o.Detail}");
        output.WriteLine($"{cases.Count} programs, {unlisted.Count} unlisted disagreements");
        Assert.Empty(unlisted);
    }
}
