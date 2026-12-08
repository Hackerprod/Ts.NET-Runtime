using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TypeSharp.Tests.Differential;

// RT-135c1: shared model of the differential fixtures (cases.jsonl + known-limits.tsv + claims.tsv + fixture.json).
// Everything here is pure data; the logic lives in DifferentialLogic so it can be tampered with in memory.

public sealed record Case(string Id, string Body, string Source, bool TscAccepts, string Node, string TagString);

public sealed record EngineResult(bool Compiled, string Text, bool TimedOut = false);

public sealed record Outcome(Case Case, string Kind, string Detail, string EngineText);

public sealed record Limit(string Class, string Kind, string Rt, string Reason, Regex Id, Regex Detail, Regex Tags,
    string TagsPattern, string IdPattern, HashSet<string> Flags)
{
    public bool ByDesign => Flags.Contains("by-design");

    public bool CatchAll => Flags.Contains("catchall");

    public bool Matches(Outcome o) => Kind == o.Kind && Id.IsMatch(o.Case.Id) && Detail.IsMatch(o.Detail) && Tags.IsMatch(o.Case.TagString);
}

public sealed record Header(string Typescript, string Node, string Prelude);

public sealed class GroupBy
{
    [JsonPropertyName("tagPrefix")] public string? TagPrefix { get; set; }

    [JsonPropertyName("idRegex")] public string? IdRegex { get; set; }

    // Ids that start with this prefix (e.g. "x.") are the curated repros and form the group "x".
    [JsonPropertyName("curated")] public string? Curated { get; set; }
}

public sealed class Oracle
{
    [JsonPropertyName("typescript")] public string Typescript { get; set; } = "";

    // Major version of node only: the outputs depend on String(function) and on error texts, not on patch releases.
    [JsonPropertyName("nodeMajor")] public int NodeMajor { get; set; }
}

public sealed class Manifest
{
    [JsonPropertyName("schema")] public int Schema { get; set; } = 1;

    [JsonPropertyName("name")] public string Name { get; set; } = "";

    [JsonPropertyName("rt")] public string Rt { get; set; } = "";

    [JsonPropertyName("question")] public string Question { get; set; } = "";

    [JsonPropertyName("oracle")] public Oracle Oracle { get; set; } = new();

    [JsonPropertyName("groupBy")] public GroupBy GroupBy { get; set; } = new();

    // Exact number of programs and SHA-256 of cases.jsonl with LF line endings: deleting an agreeing row trips them.
    [JsonPropertyName("cases")] public int Cases { get; set; }

    [JsonPropertyName("casesSha256")] public string CasesSha256 { get; set; } = "";

    // Groups of programs that share one body (the generator emits some bodies under several ids / axis tags): a ratchet,
    // because every disagreement of such a program is counted once per id.
    [JsonPropertyName("duplicateBodyGroups")] public int DuplicateBodyGroups { get; set; }

    // Same body AND same axis tags: must stay 0.
    [JsonPropertyName("exactDuplicateGroups")] public int ExactDuplicateGroups { get; set; }

    [JsonPropertyName("groupMinCases")] public SortedDictionary<string, int> GroupMinCases { get; set; } = new(StringComparer.Ordinal);

    [JsonPropertyName("requiredCurated")] public List<string> RequiredCurated { get; set; } = new();

    [JsonPropertyName("knownCurated")] public List<string> KnownCurated { get; set; } = new();

    // Classes without an RT row (LOUD, or LENIENT that is not by-design) and the most outcomes each may first-claim.
    [JsonPropertyName("untracked")] public SortedDictionary<string, int> Untracked { get; set; } = new(StringComparer.Ordinal);
}

public sealed record LedgerRow(string Id, string Kind, string Classes, string Rt, string Hash)
{
    public string FirstClass => Classes.Split('|').FirstOrDefault(c => c.EndsWith('*'))?.TrimEnd('*') ?? "-";

    public string ClassSet => string.Join('|', Classes.Split('|').Select(c => c.TrimEnd('*')));

    public string ToLine() => $"{Id}\t{Kind}\t{Classes}\t{Rt}\t{Hash}";
}
