using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using Xunit;

namespace TypeSharp.Tests;

public sealed class StringNumberRecordTests
{
    private const string Declaration = "const counts: Record<string, number> = { apples: 2, bananas: 5 };";
    private const string WriteError = "supports reads and plain whole-value assignment only";
    private const string ReadError = "reads require an exact, non-optional receiver and an ordinary static text key";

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
        Rejects(Script("""const counts: Record<string, number> = { apples: "two", bananas: 5 }; return 11;"""),
            "Record entry 'apples'", "string", "'number'");
        foreach (var source in new[] { "true", "{ label: 3 }", "label", "null" })
            Rejects(Script($$"""const label: string = "two"; const counts: Record<string, number> = { apples: {{source}} }; return 11;"""),
                "Record entry 'apples'", "'number'");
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
            """, "Record entry 'apples'");
        Rejects("""
            function make(): Record<string, number> { return { apples: "two" }; }
            export function main(): number { return 0; }
            """, "Record entry 'apples'");
        Rejects(Script("""let target: Record<string, number> = { apples: 2 }; target = { apples: "two" }; return 0;"""),
            "Record entry 'apples'");
        Rejects(Script("""let target: Record<string, number> = {}; const source = { apples: "two" }; target = source; return 0;"""),
            "Cannot assign 'Object' to variable of type 'Record<string, number>'", recordInitializer: false);
        foreach (var access in new[] { "counts[key]", "counts?.apples", """counts?.["apples"]""" })
            Rejects(Script(Declaration + "let key: string = 'apples'; return " + access + ";"), ReadError);
        foreach (var cast in new[] { "Record<string, number> | null", "Record<string, number> | string" })
        {
            foreach (var access in new[] { "counts.apples", """counts["apples"]""", "counts?.apples", """counts?.["apples"]""" })
                Rejects($$"""
                    function read(counts: {{cast}}): number { return {{access}}; }
                    export function main(): number { return 0; }
                    """, ReadError);
            Rejects(Script($"const value: {cast} = {{ apples: 2 }}; return 0;"),
                "literal requires an exact, unwrapped Record context");
            Rejects($$"""
                function read(counts: {{cast}}): number { return 25; }
                export function main(): number { return read({ apples: 2 }); }
                """, "literal requires an exact, unwrapped Record context");
        }
        Rejects(Script("""const counts: Record<string, number> = { ["apples"]: 2 }; return 0;"""),
            "require ordinary static text keys");
        Rejects(Script("const source = { apples: 2 }; const counts: Record<string, number> = { ...source }; return 0;"),
            "require ordinary static text keys");
    }

    [Fact]
    public async Task WritesOrdinaryNumericEntriesWithoutWidening()
    {
        const string start = "let counts: Record<string, number> = { apples: 2 };";
        foreach (var target in new[] { "counts.apples", """counts["apples"]""" })
        {
            foreach (var suffix in new[] { " = 5", """ = "words" """, " **= 3", """ **= "words" """, "++", "--" })
                Rejects(Script(start + target + suffix + "; return 0;"), WriteError);
            Rejects(Script(start + "++" + target + "; return 0;"), WriteError);
            Rejects(Script(start + "delete " + target + "; return 0;"), WriteError);
            Rejects(Script(start + "[" + target + "] = [5]; return 0;"), WriteError);
        }
        foreach (var operation in new[] { "counts **= 3", """counts **= "words" """, "++counts", "counts--",
                     "delete counts", "[counts] = [{ apples: 5 }]" })
            Rejects(Script(start + operation + "; return 0;"), WriteError);
        Rejects("""
            function change(counts: Record<string, number>): number { counts **= 5; return 0; }
            export function main(): number { return 0; }
            """, WriteError);
        Rejects("""
            class Holder { entry: Record<string, number>; }
            function change(holder: Holder): number { holder.entry **= 5; return 0; }
            export function main(): number { return 0; }
            """, WriteError);
        Rejects("""
            function change(items: Record<string, number>[]): number { items[0] **= 5; return 0; }
            export function main(): number { return 0; }
            """, WriteError);
        Rejects("""
            class Holder { entry: Record<string, number>; }
            function clear(holder: Holder, items: Record<string, number>[]): number {
                delete holder.entry; delete items[0]; return 0;
            }
            export function main(): number { return 0; }
            """, WriteError);
        Rejects(Script(Declaration + "counts = { apples: 4 }; return 0;"), "Cannot assign to const variable 'counts'");
        await Runs(25, Script("""const plain = { apples: 1 }; plain.apples++; plain["apples"] **= 2; return plain.apples * 5 + 5;"""));
    }

    [Fact]
    public async Task UsesTypeProvenanceWithoutCreatingRecordValue()
    {
        await Runs(25, "type Counts = Record<string, number>;" +
            Script("""const counts: Counts = { apples: 2, bananas: 5 }; return counts.apples * 10 + counts["bananas"];"""));
        Rejects("type Counts = Record<string, number>;" +
            Script("""const counts: Counts = { apples: "two" }; return 0;"""), "Record entry 'apples'");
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
