using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TypeSharp.Hosting;

namespace TypeSharp.Tests.Differential;

// RT-135c1: environment of the harness.
//   RT_DIFF_JOBS       engines running at once, shared by every fixture (default min(4, cores); 2 on a loaded 8 GB laptop)
//   RT_DIFF_TIMEOUT_S  per-program engine timeout, reported as a failure with the id (default 30)
//   RT_DIFF_DUMP       directory: <fixture>.dump.tsv with every disagreement (id, kind, detail, tags)
//   RT_DIFF_REPORT     directory: <fixture>.report.md with the numbers for the commit message
//   RT_DIFF_UPDATE=1   rewrite claims.tsv and the digest fields of fixture.json (refused when CI is set)
//   RT_DIFF_CASES      cases.jsonl of a sweep to run against RT_DIFF_FIXTURE (default NullishJoin)
public static class DifferentialEnvironment
{
    public static int Jobs => int.TryParse(Environment.GetEnvironmentVariable("RT_DIFF_JOBS"), out var j) && j > 0 ? j : Math.Min(4, Environment.ProcessorCount);

    public static TimeSpan Timeout => TimeSpan.FromSeconds(int.TryParse(Environment.GetEnvironmentVariable("RT_DIFF_TIMEOUT_S"), out var s) && s > 0 ? s : 30);

    public static bool Update => Environment.GetEnvironmentVariable("RT_DIFF_UPDATE") == "1";

    public static string? Dump => Environment.GetEnvironmentVariable("RT_DIFF_DUMP");

    public static string? Report => Environment.GetEnvironmentVariable("RT_DIFF_REPORT");
}

// The engine side. One static semaphore bounds the engines of ALL fixtures and groups; a compile failure is a rejection,
// anything else is the output of main().
public static class DifferentialEngine
{
    private static readonly SemaphoreSlim Gate = new(DifferentialEnvironment.Jobs);

    // The timeout ABANDONS the engine task (Task.Run, no cancellation) and frees its slot: a hanging program keeps using CPU and
    // memory while new engines start. On an 8 GB laptop use RT_DIFF_JOBS=2 and stop the run after the first TIMEOUT.
    public static async Task<EngineResult> RunAsync(string source)
    {
        await Gate.WaitAsync();
        try
        {
            var work = Task.Run(() => RunUnbounded(source));
            if (await Task.WhenAny(work, Task.Delay(DifferentialEnvironment.Timeout)) == work)
                return await work;
            return new EngineResult(false, $"engine did not finish within {DifferentialEnvironment.Timeout.TotalSeconds:0}s", TimedOut: true);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<EngineResult> RunUnbounded(string source)
    {
        var directory = Directory.CreateTempSubdirectory("ts-diff-");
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
                return new EngineResult(false, ex.Message.Replace("\r", " ").Replace("\n", " | "));
            }

            await using (runtime)
            {
                try { return new EngineResult(true, await runtime.InvokeAsync<string>("app", "main")); }
                catch (Exception ex) { return new EngineResult(true, "THROW " + ex.Message.Replace("\r", " ").Replace("\n", " | ")); }
            }
        }
        finally
        {
            try { directory.Delete(recursive: true); } catch (IOException) { }
        }
    }
}

public sealed class DifferentialFixture
{
    private static readonly ConcurrentDictionary<string, Lazy<DifferentialFixture>> Loaded = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, Lazy<Task<EngineResult>>> memo = new(StringComparer.Ordinal);

    private DifferentialFixture(string name, string directory)
    {
        Name = name;
        Directory = directory;
        Manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(directory, "fixture.json")))!;
        RawCases = File.ReadAllText(Path.Combine(directory, "cases.jsonl"));
        (Header, Cases) = DifferentialLogic.ParseCases(RawCases);
        LimitsText = File.ReadAllLines(Path.Combine(directory, "known-limits.tsv"));
        (Limits, LimitProblems) = DifferentialLogic.ParseLimits(LimitsText);
        var claims = Path.Combine(directory, "claims.tsv");
        ClaimsText = File.Exists(claims) ? File.ReadAllText(claims) : "";
    }

    public string Name { get; }

    public string Directory { get; }

    public Manifest Manifest { get; }

    public string RawCases { get; }

    public Header Header { get; }

    public List<Case> Cases { get; }

    public string[] LimitsText { get; }

    public List<Limit> Limits { get; }

    public List<string> LimitProblems { get; }

    public string ClaimsText { get; }

    public static string FixturesRoot => Path.Combine(AppContext.BaseDirectory, "Fixtures");

    public static IEnumerable<string> Names() => System.IO.Directory.GetDirectories(FixturesRoot)
        .Where(d => File.Exists(Path.Combine(d, "fixture.json"))).Select(Path.GetFileName).Select(n => n!).OrderBy(n => n, StringComparer.Ordinal);

    public static DifferentialFixture Get(string name) =>
        Loaded.GetOrAdd(name, n => new Lazy<DifferentialFixture>(() => new DifferentialFixture(n, Path.Combine(FixturesRoot, n)))).Value;

    public static string Roadmap => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ROADMAP.md"));

    public static string Doc => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "docs", "differential-tests.md"));

    // Memoised per case: the group tests and the fixture-level tests never run the engine twice for one program.
    public Task<EngineResult> ResultAsync(Case c) => memo.GetOrAdd(c.Id, _ => new Lazy<Task<EngineResult>>(() => DifferentialEngine.RunAsync(c.Source),
        LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    public async Task<Func<Case, EngineResult>> RunAsync(IReadOnlyCollection<Case> cases)
    {
        await Task.WhenAll(cases.Select(ResultAsync));
        return c => memo[c.Id].Value.Result;
    }

    public static string? FindSourceRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "TypeSharp.sln"))) return d.FullName;
        return null;
    }

    public static string SerializeManifest(Manifest m) => JsonSerializer.Serialize(m, new JsonSerializerOptions
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    }).Replace("\r\n", "\n") + "\n";
}
