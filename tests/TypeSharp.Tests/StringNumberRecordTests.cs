using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using Xunit;

namespace TypeSharp.Tests;

// GC-13 introduced a restricted `Record<string, number>` (reads and whole-value assignment only).
// RT-42 folded it into the general `TsRecordType` (RT-37): the same literal/copy/shadowing contracts
// hold, but dynamic keys, `?.`, computed keys, spreads and entry writes are now ordinary operations.
public sealed class StringNumberRecordTests
{
    private const string Declaration = "const counts: Record<string, number> = { apples: 2, bananas: 5 };";
    private const string EntryError = "Property 'apples'";

    [Fact]
    public async Task ReadsOrdinaryNumericEntriesThroughDotAndBracket()
    {
        foreach (var expression in new[]
        {
            """counts.apples * 10 + counts["bananas"]""",
            """counts["apples"] * 10 + counts["bananas"]""",
            "counts.apples * 10 + counts.bananas"
        })
            await Runs(25, Script(Declaration + "return " + expression + ";"));

        await Runs(2512, """
            let order: number = 0;
            function value(n: number): number { order = order * 10 + n; return n; }
            export function main(): number {
                const plain = { label: "pear" };
                const counts: Record<string, number> = { first: value(1), "late-item": value(2), total: 25 };
                return counts.total * 100 + order + plain.label.length - 4;
            }
            """);
        Rejects(Script("""const plain = { count: "two" }; const n: number = plain.count; return 0;"""),
            "to number");
    }

    [Fact]
    public async Task RejectsIncompatibleValuesAndKeepsReadsNumeric()
    {
        // Same rejection; only the wording changed (`Record entry 'apples'` -> the general literal message).
        Rejects(Script("""const counts: Record<string, number> = { apples: "two", bananas: 5 }; return 11;"""),
            EntryError, "''two''", "'number'");
        foreach (var source in new[] { "true", "{ label: 3 }", "label", "null" })
            Rejects(Script($$"""const label: string = "two"; const counts: Record<string, number> = { apples: {{source}} }; return 11;"""),
                EntryError, "'number'");
        foreach (var read in new[] { """counts["apples"]""", "counts.apples" })
            Rejects(Script(Declaration + $$"""const a: string = {{read}}; return 13;"""), "number", "string");

        await Runs(25, """
            function fromNumber(n: number): number {
                const counts: Record<string, number> = { amount: n };
                return counts.amount;
            }
            export function main(): number { return fromNumber(25); }
            """);
    }

    [Fact]
    public async Task ChecksContextualLiteralsAndRecordCopies()
    {
        await Runs(25, """
            function read(input: Record<string, number>): number { return input.apples; }
            function create(): Record<string, number> { return { apples: 2 }; }
            export function main(): number {
                const empty: Record<string, number> = {};
                let target: Record<string, number> = create();
                const previous: Record<string, number> = target;
                target = { apples: 5 };
                const next: Record<string, number> = target;
                target = previous;
                return read(target) * 10 + read({ apples: next.apples });
            }
            """);
        Rejects("""
            function read(source: Record<string, number>): number { return source.apples; }
            export function main(): number { return read({ apples: "two" }); }
            """, EntryError);
        Rejects("""
            function make(): Record<string, number> { return { apples: "two" }; }
            export function main(): number { return 0; }
            """, EntryError);
        Rejects(Script("""let target: Record<string, number> = { apples: 2 }; target = { apples: "two" }; return 0;"""),
            EntryError);
        Rejects(Script("""let target: Record<string, number> = {}; const source = { apples: "two" }; target = source; return 0;"""),
            "Cannot assign 'Object' to variable of type 'Record<string, number>'", recordInitializer: false);

        // GC-13 rejected these reads; as a general Record they are ordinary. An absent key still reads
        // as undefined at runtime (RT-25), so the static `number` is optimistic (see the arithmetic test).
        await Runs(2, Script(Declaration + "let key: string = 'apples'; return counts[key];"));
        await Runs(2, Script(Declaration + "return counts?.apples ?? 0;"));
        await Runs(5, Script(Declaration + """return counts?.["bananas"] ?? 0;"""));
        await Runs(7, Script(Declaration + "const k1: string = 'apples'; const k2: string = 'bananas'; return counts[k1] + counts[k2];"));
        // A nullable receiver still has no direct member access.
        Rejects("""
            function read(counts: Record<string, number> | null): number { return counts.apples; }
            export function main(): number { return 0; }
            """, "No member 'apples'");
        Rejects("""
            function read(counts: Record<string, number> | string): number { return counts.apples; }
            export function main(): number { return 0; }
            """, "No member 'apples'");
        await Runs(25, """
            function read(counts: Record<string, number> | null): number { return counts?.["apples"] ?? 25; }
            export function main(): number { return read(null); }
            """);
        await Runs(2, Script("const value: Record<string, number> | null = { apples: 2 }; return value?.apples ?? 0;"));
        await Runs(25, """
            function read(counts: Record<string, number> | null): number { return counts === null ? 25 : 0; }
            export function main(): number { return read({ apples: 2 }) + 25; }
            """);
        // Computed keys and spreads in literals are ordinary now.
        await Runs(2, Script("""const counts: Record<string, number> = { ["apples"]: 2 }; return counts.apples;"""));
        await Runs(2, Script("const source = { apples: 2 }; const counts: Record<string, number> = { ...source }; return counts.apples;"));
    }

    [Fact]
    public async Task WritesOrdinaryNumericEntriesWithoutWidening()
    {
        const string start = "let counts: Record<string, number> = { apples: 2 };";
        // Entry writes were rejected under GC-13; they are plain stores now.
        foreach (var target in new[] { "counts.apples", """counts["apples"]""" })
        {
            await Runs(5, Script(start + target + " = 5; return counts.apples;"));
            await Runs(8, Script(start + target + " **= 3; return counts.apples;"));
            await Runs(3, Script(start + target + "++; return counts.apples;"));
            await Runs(1, Script(start + target + "--; return counts.apples;"));
            await Runs(3, Script(start + "++" + target + "; return counts.apples;"));
            await Runs(1, Script(start + "delete " + target + "; return counts.apples === undefined ? 1 : 0;"));
            await Runs(5, Script(start + "[" + target + "] = [5]; return counts.apples;"));
            // Widening is still refused: the entry is a number.
            Rejects(Script(start + target + """ = "words"; return 0;"""),
                "Cannot assign ''words'' to variable of type 'number'");
        }
        // The variable itself is still a Record, not a number.
        Rejects(Script(start + "counts **= 3; return 0;"), "Cannot assign 'number' to variable of type 'Record<string, number>'");
        Rejects("""
            function change(counts: Record<string, number>): number { counts **= 5; return 0; }
            export function main(): number { return 0; }
            """, "Cannot assign 'number' to variable of type 'Record<string, number>'");
        Rejects("""
            class Holder { entry: Record<string, number>; }
            function change(holder: Holder): number { holder.entry **= 5; return 0; }
            export function main(): number { return 0; }
            """, "Cannot assign 'number' to variable of type 'Record<string, number>'");
        Rejects("""
            function change(items: Record<string, number>[]): number { items[0] **= 5; return 0; }
            export function main(): number { return 0; }
            """, "Cannot assign 'number' to variable of type 'Record<string, number>'");
        Rejects(Script(Declaration + "counts = { apples: 4 }; return 0;"), "Cannot assign to const variable 'counts'");
        await Runs(25, Script("""const plain = { apples: 1 }; plain.apples++; plain["apples"] **= 2; return plain.apples * 5 + 5;"""));
    }

    [Fact]
    public async Task UsesTypeProvenanceWithoutCreatingRecordValue()
    {
        await Runs(25, "type Counts = Record<string, number>;" +
            Script("""const counts: Counts = { apples: 2, bananas: 5 }; return counts.apples * 10 + counts["bananas"];"""));
        Rejects("type Counts = Record<string, number>;" +
            Script("""const counts: Counts = { apples: "two" }; return 0;"""), EntryError);
        foreach (var definition in new[]
        {
            "type Record<K, V> = { apples: K; bananas: V; };",
            "interface Record<K, V> { apples: K; bananas: V; }"
        })
            await Runs(45, definition + Script("""
                const counts: Record<string, number> = { apples: "ripe", bananas: 5 };
                return counts.apples.length * 10 + counts.bananas;
                """));
        await Runs(25, """
            class Record<K, V> { apples: number = 2; bananas: number = 5; }
            function value(x: Record<string, number>): number { return x.apples; }
            export function main(): number {
                const item = new Record<string, number>();
                const ordinary = new Record();
                return value(item) * 10 + ordinary.bananas;
            }
            """);
        foreach (var (definition, value) in new[]
        {
            ("", "{ mark: 2 }"),
            ("class Marker { mark: number = 2; }", "new Marker()")
        })
            await Runs(25, definition + Script($$"""
                const Record = {{value}};
                const counts: Record<string, number> = { apples: 5 };
                return Record.mark * 10 + counts.apples;
                """));
        await Runs(25, Script("""
            let measured: number = 0;
            {
                class Record<K,V> { mark: number = 2; }
                function value(x: Record<string, number>): number { return x.mark; }
                measured = value(new Record<string, number>());
            }
            const counts: Record<string, number> = { apples: 5 };
            return measured * 10 + counts.apples;
            """));
        await Runs(25, Script("""
            const Factory = class Record { mark: number = 2; };
            const item = new Factory();
            const counts: Record<string, number> = { apples: 5 };
            return item.mark * 10 + counts.apples;
            """));
        foreach (var expression in new[] { "Record", "Record()", "Record.keys" })
            Rejects(Script($"const value = {expression}; return 0;"), "Undefined", "Record");
        Rejects(Script("const value = new Record(); return 0;"), "is a type, not a constructor");
        Rejects(Script("const value = new Record<string, number>(); return 0;"), "is a type, not a constructor");
        Rejects("type Counts = Record<string, number>;" + Script("const value = new Counts(); return 0;"),
            "is a type, not a constructor");
    }

    [Fact]
    public async Task PreservesOrdinaryIndexReadonlyAndObjectNamespaceControls()
    {
        await Runs(25, Script("const values: ReadonlyArray<number> = [2, 5]; return values[0] * 10 + values[1];"));
        foreach (var qualifier in new[] { "", "readonly " })
        {
            var declaration = $$"""
                class Counts {
                    {{qualifier}}[key: string]: number;
                    apples: number = 2;
                    bananas: number = 5;
                }
                """;
            await Runs(25, declaration + Script("""const counts: Counts = new Counts(); return counts.apples * 10 + counts["bananas"];"""));
            Rejects(declaration + Script("""const counts = new Counts(); const read: string = counts["apples"]; return 0;"""),
                "number", "string");
        }
        await Runs(25, """
            interface Entries { value: number; }
            class Local { value: number = 2; }
            export function main(): number {
                const named: Entries = new Local();
                const ordinary = { apples: 5 };
                const keys = Object.keys(ordinary);
                return named.value * 10 + ordinary.apples + keys.length - 1;
            }
            """);
        await Runs(25, """
            class Local { keys(value: number): number { return value + 1; } }
            export function main(): number { const Object = new Local(); return Object.keys(24); }
            """);
    }

    private static string Script(string body) => "export function main(): number { " + body + " }";

    private static async Task Runs(int expected, string text)
    {
        var dir = Directory.CreateTempSubdirectory("record-positive-");
        try
        {
            var file = Path.Combine(dir.FullName, "app.ts");
            File.WriteAllText(file, text);
            var compiler = Compile(dir.FullName, file);
            Assert.False(compiler.Diagnostics.HasErrors, string.Join("\n", compiler.Diagnostics.All));
            Assert.Single(compiler.CompiledModules);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(file).BuildAsync();
            Assert.Equal((double)expected, await runtime.InvokeAsync<double>("app", "main"));
        }
        finally { dir.Delete(recursive: true); }
    }

    private static void Rejects(string text, string first, string? second = null, string? third = null,
        bool recordInitializer = true)
    {
        var dir = Directory.CreateTempSubdirectory("record-negative-");
        try
        {
            var file = Path.Combine(dir.FullName, "app.ts");
            File.WriteAllText(file, text);
            var parser = new Parser(new Lexer(text, file).Tokenize());
            parser.Parse(file);
            Assert.Empty(parser.Diagnostics);

            var compiler = Compile(dir.FullName, file);
            var diagnostics = compiler.Diagnostics.All.Select(d => d.Message).ToArray();
            Assert.True(compiler.Diagnostics.HasErrors, text);
            Assert.Empty(compiler.CompiledModules);
            Assert.True(diagnostics.Any(message => message.Contains(first, StringComparison.Ordinal) &&
                (second is null || message.Contains(second, StringComparison.Ordinal)) &&
                (third is null || message.Contains(third, StringComparison.Ordinal))),
                text + "\n" + string.Join("\n", diagnostics));
            if (recordInitializer)
                Assert.DoesNotContain(diagnostics, d => d.Contains("Cannot assign 'Object' to variable of type 'Record<string, number>'"));
        }
        finally { dir.Delete(recursive: true); }
    }

    private static TypeScriptCompilation Compile(string root, string file)
    {
        var compiler = new TypeScriptCompilation(root);
        compiler.AddSourceFile(file);
        compiler.Compile();
        return compiler;
    }
}
