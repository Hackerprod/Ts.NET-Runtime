using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TypeSharp.Tests.Differential;

// RT-135c1: the pure functions of the differential harness. Nothing here touches the engine, the disk or the environment,
// so DifferentialTamperTests can alter any input in memory and assert the exact failure.
public static class DifferentialLogic
{
    public static readonly string[] KnownFlags = { "by-design", "catchall" };

    // ---- cases.jsonl -------------------------------------------------------------------------------------------

    public static string NormalizeLf(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    public static string Sha256Lf(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(NormalizeLf(text)))).ToLowerInvariant();

    public static (Header Header, List<Case> Cases) ParseCases(string text)
    {
        var lines = NormalizeLf(text).Split('\n').Where(l => l.Length > 0).ToList();
        var h = JsonDocument.Parse(lines[0]).RootElement;
        var header = new Header(h.GetProperty("typescript").GetString()!, h.GetProperty("node").GetString()!, h.GetProperty("prelude").GetString()!);
        var cases = new List<Case>();
        foreach (var line in lines.Skip(1))
        {
            var e = JsonDocument.Parse(line).RootElement;
            var tags = e.TryGetProperty("tags", out var t) ? t.EnumerateArray().Select(x => x.GetString()).ToArray() : Array.Empty<string?>();
            var body = e.GetProperty("body").GetString()!;
            cases.Add(new Case(e.GetProperty("id").GetString()!, body, header.Prelude + body, e.GetProperty("tsc").GetString()!.Length == 0,
                e.GetProperty("node").GetString()!, " " + string.Join(' ', tags) + " "));
        }

        return (header, cases);
    }

    public static string? GroupOf(Case c, Manifest m)
    {
        var g = m.GroupBy;
        if (g.Curated != null && c.Id.StartsWith(g.Curated, StringComparison.Ordinal))
            return "x";
        if (g.TagPrefix != null)
        {
            var tags = c.TagString.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t.StartsWith(g.TagPrefix, StringComparison.Ordinal)).ToList();
            return tags.Count == 1 ? tags[0] : null;
        }

        if (g.IdRegex != null)
        {
            var match = Regex.Match(c.Id, g.IdRegex);
            return match.Success ? match.Groups[1].Value : null;
        }

        return null;
    }

    public static List<string> ValidateCases(string rawText, Header header, IReadOnlyList<Case> cases, Manifest m)
    {
        var problems = new List<string>();
        if (cases.Count != m.Cases)
            problems.Add($"cases.jsonl holds {cases.Count} programs but fixture.json says {m.Cases}: a row was added or deleted (update with RT_DIFF_UPDATE=1 and review the diff)");
        var sha = Sha256Lf(rawText);
        if (sha != m.CasesSha256)
            problems.Add($"cases.jsonl SHA-256 (LF) is {sha} but fixture.json says {m.CasesSha256}");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in cases)
        {
            if (!Regex.IsMatch(c.Id, @"^[A-Za-z0-9._-]+$")) problems.Add($"id '{c.Id}' has characters outside [A-Za-z0-9._-]");
            if (!ids.Add(c.Id)) problems.Add($"duplicate id '{c.Id}'");
        }

        foreach (var id in m.RequiredCurated)
            if (!ids.Contains(id)) problems.Add($"the repro row '{id}' is missing from cases.jsonl");
        foreach (var id in m.KnownCurated)
            if (!ids.Contains(id)) problems.Add($"knownCurated '{id}' is not a row of cases.jsonl");

        // The groups must partition the cases: every case in exactly one group, and the sizes add up.
        var groups = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var c in cases)
        {
            var g = GroupOf(c, m);
            if (g == null) { problems.Add($"case '{c.Id}' belongs to no group (or to several)"); continue; }
            groups[g] = groups.GetValueOrDefault(g) + 1;
        }

        if (groups.Values.Sum() + cases.Count(c => GroupOf(c, m) == null) != cases.Count)
            problems.Add("the sizes of the groups do not add up to the number of cases");
        foreach (var (g, min) in m.GroupMinCases)
            if (groups.GetValueOrDefault(g) < min) problems.Add($"group '{g}' has {groups.GetValueOrDefault(g)} programs, fixture.json requires at least {min}");
        foreach (var g in groups.Keys.Where(g => !m.GroupMinCases.ContainsKey(g)))
            problems.Add($"group '{g}' is not listed in fixture.json groupMinCases");

        // The dedup identity of a program is its body AND its axis tags (the same body under other tags is a different claim).
        var (byBody, exact) = DuplicateCounts(cases);
        if (byBody != m.DuplicateBodyGroups)
            problems.Add($"{byBody} groups of programs share one body, fixture.json says {m.DuplicateBodyGroups}");
        if (exact != m.ExactDuplicateGroups)
            problems.Add($"{exact} groups of programs share body and tags, fixture.json says {m.ExactDuplicateGroups}");

        if (header.Typescript != m.Oracle.Typescript)
            problems.Add($"oracle typescript is {header.Typescript} but fixture.json pins {m.Oracle.Typescript}");
        var nodeMajor = Regex.Match(header.Node, @"^v?(\d+)\.");
        if (!nodeMajor.Success || int.Parse(nodeMajor.Groups[1].Value) != m.Oracle.NodeMajor)
            problems.Add($"oracle node is {header.Node} but fixture.json pins major {m.Oracle.NodeMajor}");
        return problems;
    }

    public static (int ByBody, int Exact) DuplicateCounts(IEnumerable<Case> cases)
    {
        var list = cases.ToList();
        var byBody = list.GroupBy(c => c.Body, StringComparer.Ordinal).Count(g => g.Count() > 1);
        var exact = list.GroupBy(c => c.Body + "\u0001" + c.TagString, StringComparer.Ordinal).Count(g => g.Count() > 1);
        return (byBody, exact);
    }

    public static Dictionary<string, int> GroupSizes(IEnumerable<Case> cases, Manifest m) => cases
        .Select(c => GroupOf(c, m)).Where(g => g != null).GroupBy(g => g!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

    // ---- known-limits.tsv --------------------------------------------------------------------------------------

    public static (List<Limit> Limits, List<string> Problems) ParseLimits(IEnumerable<string> lines)
    {
        var limits = new List<Limit>();
        var problems = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var f = line.Split('\t');
            if (f.Length < 5) { problems.Add($"known-limits row with {f.Length} columns (5 at least): {Trim(line, 60)}"); continue; }
            if (f[1] is not ("SILENT" or "LOUD" or "LENIENT")) { problems.Add($"class '{f[0]}': unknown kind '{f[1]}'"); continue; }
            var flags = (f.Length > 7 ? f[7] : "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
            foreach (var flag in flags.Where(x => !KnownFlags.Contains(x))) problems.Add($"class '{f[0]}': unknown flag '{flag}'");
            var detailPattern = f.Length > 5 && f[5].Length > 0 ? f[5] : ".*";
            var tagsPattern = f.Length > 6 && f[6].Length > 0 ? f[6] : ".*";
            try
            {
                limits.Add(new Limit(f[0], f[1], f[2], f[3], new Regex(f[4], RegexOptions.CultureInvariant),
                    new Regex(detailPattern, RegexOptions.CultureInvariant | RegexOptions.Singleline),
                    new Regex(tagsPattern, RegexOptions.CultureInvariant), tagsPattern, f[4], flags));
            }
            catch (ArgumentException ex)
            {
                problems.Add($"class '{f[0]}': a regex does not compile ({ex.Message})");
            }
        }

        return (limits, problems);
    }

    private static bool OpenRtRow(string roadmap, string rt) =>
        Regex.IsMatch(roadmap, @"^\| " + Regex.Escape(rt) + @" \|", RegexOptions.Multiline);

    // Data checks that need neither the engine nor node: limits against ROADMAP.md (open rows only), the documentation of
    // the by-design classes, the manifest ceilings and the cases themselves.
    public static List<string> ValidateLimits(IReadOnlyList<Limit> limits, string roadmap, string doc, Manifest m, IReadOnlyList<Case> cases)
    {
        var problems = new List<string>();
        foreach (var dup in limits.GroupBy(l => l.Class, StringComparer.Ordinal).Where(g => g.Count() > 1))
            problems.Add($"class '{dup.Key}' is defined {dup.Count()} times");

        foreach (var l in limits)
        {
            var tracked = l.Rt != "-";
            if (tracked && !Regex.IsMatch(l.Rt, @"^RT-\d+[a-z]?\d*$")) problems.Add($"class '{l.Class}': '{l.Rt}' is not an RT number");
            else if (tracked && !OpenRtRow(roadmap, l.Rt))
                problems.Add($"class '{l.Class}' cites {l.Rt}, which is not an OPEN row of ROADMAP.md (a closed or missing ticket cannot keep a class alive)");
            if (l.Kind == "SILENT" && !tracked) problems.Add($"silent class '{l.Class}' needs an open RT number");
            if (l.ByDesign && l.Kind != "LENIENT") problems.Add($"class '{l.Class}': only LENIENT classes can be by-design");
            if (l.ByDesign && tracked) problems.Add($"class '{l.Class}' is by-design and cites {l.Rt}: pick one");
            if (l.ByDesign && !ByDesignSection(doc).Contains("`" + l.Class + "`", StringComparison.Ordinal))
                problems.Add($"by-design class '{l.Class}' is not documented in the section 'Límites por diseño' of docs/differential-tests.md (anchor: its name in backticks)");
            var untracked = !tracked && !(l.Kind == "LENIENT" && l.ByDesign) && l.Kind != "SILENT";
            if (untracked && !m.Untracked.ContainsKey(l.Class))
                problems.Add($"class '{l.Class}' ({l.Kind}) has no RT row and is not listed in fixture.json untracked: file an RT row" + (l.Kind == "LENIENT" ? " or mark it by-design" : ""));
            if (!untracked && m.Untracked.ContainsKey(l.Class))
                problems.Add($"fixture.json lists '{l.Class}' as untracked but it now has an RT row or is by-design: remove it from untracked");

            if (cases.Count > 0)
            {
                if (!cases.Any(c => l.Id.IsMatch(c.Id) && l.Tags.IsMatch(c.TagString)))
                    problems.Add($"class '{l.Class}': its id and tags regexes match no case of cases.jsonl");
                var tagSet = cases.SelectMany(c => c.TagString.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.Ordinal);
                foreach (var token in TagTokens(l.TagsPattern).Distinct())
                    if (!tagSet.Contains(token)) problems.Add($"class '{l.Class}': the tag '{token}' of its tags regex occurs in no case");
            }
        }

        foreach (var name in m.Untracked.Keys.Where(n => limits.All(l => l.Class != n)))
            problems.Add($"fixture.json untracked lists '{name}', which is not a class of known-limits.tsv");
        return problems;
    }

    // Text of the section "## Límites por diseño" up to the next heading: the only place that documents by-design classes.
    public static string ByDesignSection(string doc)
    {
        var m = Regex.Match(NormalizeLf(doc), @"^## Límites por diseño[^\n]*\n(.*?)(?=^## |\z)", RegexOptions.Multiline | RegexOptions.Singleline);
        return m.Success ? m.Groups[1].Value : "";
    }

    // Tag tokens mentioned by a tags regex: alternations `prefix(a|b)` and lookaheads `(?=.* tag )`.
    public static IEnumerable<string> TagTokens(string pattern)
    {
        foreach (Match m in Regex.Matches(pattern, @"([A-Za-z0-9:]*)\(([A-Za-z0-9:|]+)\)"))
            foreach (var alt in m.Groups[2].Value.Split('|'))
                yield return m.Groups[1].Value + alt;
        foreach (Match m in Regex.Matches(pattern, @"\(\?=\.\* ([A-Za-z0-9:]+) \)"))
            yield return m.Groups[1].Value;
    }

    // The same class name must carry the same RT in every fixture.
    public static List<string> CrossFixture(IEnumerable<(string Fixture, IReadOnlyList<Limit> Limits)> all)
    {
        var problems = new List<string>();
        var rows = all.SelectMany(f => f.Limits.Select(l => (f.Fixture, l))).GroupBy(x => x.l.Class, StringComparer.Ordinal);
        foreach (var g in rows)
        {
            var rts = g.Select(x => x.l.Rt).Distinct().ToList();
            if (rts.Count > 1)
                problems.Add($"class '{g.Key}' carries different RT numbers: " + string.Join(", ", g.Select(x => $"{x.Fixture}={x.l.Rt}")));
            var designs = g.Select(x => x.l.ByDesign).Distinct().ToList();
            if (designs.Count > 1)
                problems.Add($"class '{g.Key}' is by-design in one fixture and not in another");
        }

        return problems;
    }

    // ---- engine result against the oracle ----------------------------------------------------------------------

    public static Outcome? Compare(Case c, EngineResult r)
    {
        if (r.TimedOut) return new Outcome(c, "TIMEOUT", r.Text, r.Text);
        if (!c.TscAccepts)
            return r.Compiled ? new Outcome(c, "LENIENT", r.Text, r.Text) : null;
        if (!r.Compiled)
            return new Outcome(c, "LOUD", r.Text, r.Text);
        return r.Text == c.Node ? null : new Outcome(c, "SILENT", $"engine={r.Text} node={c.Node}", r.Text);
    }

    // First matching row wins (the semantics of the original tests); the others are the secondary claimants.
    public static List<Limit> Claimants(Outcome o, IReadOnlyList<Limit> limits) => limits.Where(l => l.Matches(o)).ToList();

    // Problems of one group: unlisted disagreements and curated repros outside the documented list.
    public static List<string> GroupProblems(IEnumerable<Case> group, Func<Case, EngineResult> result, IReadOnlyList<Limit> limits, Manifest m)
    {
        var problems = new List<string>();
        foreach (var c in group.OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            var o = Compare(c, result(c));
            var curated = m.GroupBy.Curated != null && c.Id.StartsWith(m.GroupBy.Curated, StringComparison.Ordinal);
            var known = m.KnownCurated.Contains(c.Id);
            if (o == null)
            {
                if (known) problems.Add($"curated program '{c.Id}' no longer disagrees: remove it from knownCurated");
                continue;
            }

            if (curated && !known) problems.Add($"curated program disagrees with the oracle: {c.Id}");
            if (Claimants(o, limits).Count == 0) problems.Add($"unlisted {o.Kind}: {c.Id}: {Trim(o.Detail, 200)}");
        }

        return problems;
    }

    public static List<Outcome> Outcomes(IEnumerable<Case> cases, Func<Case, EngineResult> result) => cases
        .OrderBy(c => c.Id, StringComparer.Ordinal).Select(c => Compare(c, result(c))).Where(o => o != null).Select(o => o!).ToList();

    // Whole-fixture class checks: stale (matches nothing), shadowed (matches but is never the first claimant), ceilings.
    public static List<string> ClassUsageProblems(IReadOnlyList<Outcome> outcomes, IReadOnlyList<Limit> limits, Manifest m)
    {
        var problems = new List<string>();
        var matched = new HashSet<string>();
        var first = new Dictionary<string, int>();
        foreach (var o in outcomes)
        {
            var cl = Claimants(o, limits);
            foreach (var l in cl) matched.Add(l.Class);
            if (cl.Count > 0) first[cl[0].Class] = first.GetValueOrDefault(cl[0].Class) + 1;
        }

        foreach (var l in limits)
        {
            if (!matched.Contains(l.Class)) problems.Add($"stale class '{l.Class}' no longer disagrees with the oracle: remove it");
            else if (!first.ContainsKey(l.Class)) problems.Add($"shadowed class '{l.Class}' matches outcomes but never claims one first: reorder or remove it");
        }

        foreach (var (name, ceiling) in m.Untracked)
            if (first.GetValueOrDefault(name) > ceiling)
                problems.Add($"untracked class '{name}' first-claims {first.GetValueOrDefault(name)} outcomes, its ceiling in fixture.json is {ceiling}: file an RT row instead of widening it");
        return problems;
    }

    // ---- claims.tsv (the ledger) -------------------------------------------------------------------------------

    public static string NormalizeEngineText(string text) => Regex.Replace(text, @"TypeSharp\.[A-Za-z0-9_.]+", "<net-type>");

    public static string ShortHash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(NormalizeEngineText(text)))).ToLowerInvariant()[..6];

    public static List<LedgerRow> BuildLedger(IEnumerable<Outcome> outcomes, IReadOnlyList<Limit> limits)
    {
        var rows = new List<LedgerRow>();
        foreach (var o in outcomes.OrderBy(o => o.Case.Id, StringComparer.Ordinal))
        {
            var cl = Claimants(o, limits);
            var classes = cl.Count == 0 ? "-" : string.Join('|', cl.OrderBy(l => l.Class, StringComparer.Ordinal).Select(l => l.Class + (ReferenceEquals(l, cl[0]) ? "*" : "")));
            rows.Add(new LedgerRow(o.Case.Id, o.Kind, classes, cl.Count == 0 ? "-" : cl[0].Rt, o.Kind == "SILENT" ? ShortHash(o.EngineText) : "-"));
        }

        return rows;
    }

    public static string LedgerHeader(string fixture) =>
        $"# Claim ledger of {fixture}: one row per disagreement between the engine and the oracle (generated by the differential harness, RT_DIFF_UPDATE=1; review the diff).\n" +
        "# Columns: id, kind, classes (all matching known-limits classes, the first claimant marked with *), RT of the first claimant, hash of the normalised engine output (SILENT only).\n";

    public static string LedgerText(string fixture, IEnumerable<LedgerRow> rows) =>
        LedgerHeader(fixture) + string.Concat(rows.Select(r => r.ToLine() + "\n"));

    public static List<LedgerRow> ParseLedger(string text) => NormalizeLf(text).Split('\n').Where(l => l.Length > 0 && !l.StartsWith('#'))
        .Select(l => l.Split('\t')).Select(f => new LedgerRow(f[0], f[1], f[2], f[3], f[4])).ToList();

    // Differences between the checked-in ledger and the computed one, grouped in the buckets a reviewer reads.
    public static SortedDictionary<string, List<string>> DiffLedger(IReadOnlyList<LedgerRow> expected, IReadOnlyList<LedgerRow> actual)
    {
        var buckets = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(string bucket, string line) { if (!buckets.TryGetValue(bucket, out var l)) buckets[bucket] = l = new(); l.Add(line); }
        var exp = expected.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        var act = actual.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var id in act.Keys.Where(k => !exp.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal))
            Add("newly disagreeing", $"{id} ({act[id].Kind}, {act[id].Classes})");
        foreach (var id in exp.Keys.Where(k => !act.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal))
            Add("now agreeing (fixed or row removed)", $"{id} ({exp[id].Kind}, {exp[id].Classes})");
        foreach (var id in act.Keys.Where(k => exp.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal))
        {
            var e = exp[id];
            var a = act[id];
            if (e.Kind != a.Kind || e.FirstClass != a.FirstClass) Add("moved to another first class", $"{id}: {e.Kind}/{e.FirstClass} -> {a.Kind}/{a.FirstClass}");
            else if (e.ClassSet != a.ClassSet) Add("secondary class set changed", $"{id}: {e.Classes} -> {a.Classes}");
            else if (e.Rt != a.Rt) Add("RT of the first class changed", $"{id}: {e.Rt} -> {a.Rt}");
            else if (e.Hash != a.Hash) Add("SILENT output changed", $"{id}: {e.Hash} -> {a.Hash}");
        }

        return buckets;
    }

    public static string FormatBuckets(SortedDictionary<string, List<string>> buckets, int perBucket = 25)
    {
        var sb = new StringBuilder();
        foreach (var (bucket, lines) in buckets)
        {
            sb.AppendLine($"[{bucket}] {lines.Count}");
            foreach (var l in lines.Take(perBucket)) sb.AppendLine("  " + l);
            if (lines.Count > perBucket) sb.AppendLine($"  ... {lines.Count - perBucket} more");
        }

        return sb.ToString();
    }

    // ---- report (RT_DIFF_REPORT) -------------------------------------------------------------------------------

    public static string Report(string fixture, Manifest m, Header header, IReadOnlyList<Case> cases, IReadOnlyList<Outcome> outcomes, IReadOnlyList<Limit> limits, string roadmap)
    {
        string Priority(string rt)
        {
            var row = Regex.Match(roadmap, @"^\| " + Regex.Escape(rt) + @" \| ([^|]+) \|", RegexOptions.Multiline);
            return row.Success ? row.Groups[1].Value.Trim() : "?";
        }

        var claimed = outcomes.Select(o => (o, cl: Claimants(o, limits))).ToList();
        var accepted = cases.Count(c => c.TscAccepts);
        var (byBody, exact) = DuplicateCounts(cases);
        var sb = new StringBuilder();
        sb.AppendLine($"Fixture {fixture} ({m.Rt}): {cases.Count} programs, {accepted} tsc-accepted, tsc {header.Typescript}, node {header.Node}, {GroupSizes(cases, m).Count} groups");
        var kinds = string.Join(" / ", new[] { "SILENT", "LOUD", "LENIENT" }.Select(k => $"{k} {outcomes.Count(o => o.Kind == k)}"));
        sb.AppendLine($"Disagreements: {outcomes.Count} = {kinds}");
        var distinct = outcomes.Select(o => o.Case.Body).Distinct(StringComparer.Ordinal).Count();
        sb.AppendLine($"Duplicate bodies: {byBody} groups share a body (exact duplicates {exact}); disagreements over distinct bodies: {distinct}");
        foreach (var kind in new[] { "SILENT", "LOUD", "LENIENT" })
        {
            var byRt = claimed.Where(x => x.o.Kind == kind && x.cl.Count > 0).GroupBy(x => x.cl[0].ByDesign ? "by-design" : x.cl[0].Rt)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => g.Key.StartsWith("RT-", StringComparison.Ordinal) ? $"{g.Key} ({Priority(g.Key)}) {g.Count()}" : $"{g.Key} {g.Count()}");
            sb.AppendLine($"{kind} by first class RT: " + string.Join(", ", byRt));
        }

        sb.AppendLine("Classes: " + string.Join("; ", limits.Select(l => $"{l.Class} [{l.Kind}] -> {(l.ByDesign ? "by-design" : l.Rt + (l.Rt == "-" ? "" : " (" + Priority(l.Rt) + ")"))}")));
        var multi = claimed.Count(x => x.cl.Count > 1);
        var multiRt = claimed.Count(x => x.cl.Select(l => l.Rt).Distinct().Count() > 1);
        var weak = claimed.Count(x => x.cl.Count > 0 && x.cl.All(l => l.CatchAll));
        sb.AppendLine($"Multi-claimed outcomes: {multi} ({multiRt} across different RT); weakly explained (only catch-all classes): {weak}");
        sb.AppendLine($"Untracked classes: {m.Untracked.Count} ({string.Join(", ", m.Untracked.Select(kv => kv.Key + "<=" + kv.Value))})");
        return sb.ToString();
    }

    private static string Trim(string s, int n) => s.Length <= n ? s : s[..n];
}
