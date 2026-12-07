using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TypeSharp.Hosting;
using Xunit;

namespace TypeSharp.Tests;

// RT-135a: differential test of the type of `c ? a : b`. Fixtures/ConditionalJoin/cases.jsonl holds generated programs
// (branch types x positions x consumers) with the verdict of tsc 5.9.3 --strict and the output of node, produced by
// generate.js; this test needs neither. Every disagreement between the engine and the oracle must be listed by class
// in Fixtures/ConditionalJoin/known-limits.tsv, and a class that no longer disagrees must be removed from it.
public sealed class Rt135aConditionalDifferentialTests
{
    private sealed record Case(string Id, string Source, bool TscAccepts, string Node);

    private sealed record Outcome(Case Case, string Kind, string Detail);

    private sealed record Limit(string Class, string Kind, string Rt, string Reason, Regex Id, Regex Detail);

    // Curated programs that still disagree with the oracle: the int32 width of integer literals (RT-137) and the
    // array literal whose first element is an integer literal.
    private static readonly HashSet<string> KnownCurated = new(StringComparer.Ordinal)
    {
        "x.objectLiteralWidth.add", "x.intLiteralPair.add", "x.mustShape.add", "x.arrayLiteral.length", "x.unresolvedT.assign",
        "x.mustUnresolved.assign", "x.wrapUnresolved.assign", "x.bigintNumber.compare", "x.strArray.isArray",
        "x.arrayUnrelated.join", "x.arrayUnrelated.map", "x.arrayUnrelated.forof", "x.genericInstance.union",
        "x.ifaceMethods.member", "x.inNarrowing.absorbed", "x.objectLiteralWidth.absorbedWrite"
    };

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "ConditionalJoin", name);

    private static List<Case> LoadCases()
    {
        var lines = File.ReadAllLines(FixturePath("cases.jsonl"));
        var header = JsonDocument.Parse(lines[0]).RootElement;
        var prelude = header.GetProperty("prelude").GetString()!;
        var cases = new List<Case>();
        foreach (var line in lines.Skip(1).Where(l => l.Length > 0))
        {
            var e = JsonDocument.Parse(line).RootElement;
            cases.Add(new Case(e.GetProperty("id").GetString()!, prelude + e.GetProperty("body").GetString(),
                e.GetProperty("tsc").GetString()!.Length == 0, e.GetProperty("node").GetString()!));
        }

        return cases;
    }

    private static List<Limit> LoadLimits() => File.ReadAllLines(FixturePath("known-limits.tsv"))
        .Where(l => l.Length > 0 && !l.StartsWith('#'))
        .Select(l => l.Split('\t'))
        .Select(f => new Limit(f[0], f[1], f[2], f[3], new Regex(f[4], RegexOptions.CultureInvariant),
            new Regex(f.Length > 5 ? f[5] : ".*", RegexOptions.CultureInvariant | RegexOptions.Singleline)))
        .ToList();

    // The engine side: a compile failure is a rejection, anything else is the output of main().
    private static async Task<(bool Compiled, string Text)> RunEngine(string source)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt135a-");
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
    public async Task Rt135a_EveryDisagreementWithNodeAndTscIsAKnownLimit()
    {
        var cases = LoadCases();
        Assert.True(cases.Count >= 150, "the fixture must hold at least 150 programs");
        var outcomes = new ConcurrentBag<Outcome>();
        await Parallel.ForEachAsync(cases, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) },
            async (c, _) =>
            {
                var (compiled, text) = await RunEngine(c.Source);
                var o = Compare(c, compiled, text);
                if (o != null) outcomes.Add(o);
            });

        var dump = Environment.GetEnvironmentVariable("RT135A_DUMP");
        if (!string.IsNullOrEmpty(dump))
            File.WriteAllLines(dump, outcomes.OrderBy(o => o.Case.Id, StringComparer.Ordinal)
                .Select(o => $"{o.Case.Id}\t{o.Kind}\t{o.Detail}"));

        // The curated programs (x.*) are the reported shapes: all of them agree except the documented ones in KnownCurated.
        var curated = outcomes.Where(o => o.Case.Id.StartsWith("x.", StringComparison.Ordinal) && !KnownCurated.Contains(o.Case.Id))
            .Select(o => o.Case.Id).OrderBy(id => id, StringComparer.Ordinal).ToList();
        Assert.True(curated.Count == 0, "curated programs disagree with the oracle: " + string.Join(", ", curated));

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
            var limit = limits.FirstOrDefault(l => l.Kind == o.Kind && l.Id.IsMatch(o.Case.Id) && l.Detail.IsMatch(o.Detail));
            if (limit == null) problems.AppendLine($"unlisted {o.Kind}: {o.Case.Id}: {Trim(o.Detail)}");
            else used.Add(limit.Class);
        }

        foreach (var l in limits.Where(l => !used.Contains(l.Class)))
            problems.AppendLine($"known limit '{l.Class}' no longer disagrees with the oracle: remove it");
        Assert.True(problems.Length == 0, problems.ToString());
    }

    private static string Trim(string s) => s.Length <= 200 ? s : s[..200];
}
