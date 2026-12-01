using TypeSharp.Hosting;
using Xunit;

namespace TypeSharp.Tests;

public sealed class NumericEnumMemberTests
{
    private const string Mode = "enum Mode { Off, Idle, Active } ";
    private const string Unsupported = "Unsupported enum value access";

    [Fact]
    public async Task ReadsImplicitMembersOfEarlierTopLevelEnums()
    {
        await HasValue(Mode + "export function main(): number { return (Mode.Active); }", 2);
        await HasValue(Mode + """
            function numberArg(n: number): number { return n; }
            export function main(): number { return numberArg(Mode.Off * 100 + Mode.Idle * 10 + Mode.Active); }
            """, 12);
        await HasValue(Mode + """
            enum State { Idle, Active }
            export function main(): number {
                const reverse: number = State.Active * 10 + Mode.Active;
                return Mode.Active * 10 + State.Active + reverse - 12;
            }
            """, 21);
    }

    [Fact]
    public async Task ResolvesExactDecimalSeedsAndResets()
    {
        await HasValue("enum Mode { A = 7, B } export function main(): number { return Mode.B; }", 8);
        await HasValue("enum Mode { A = 7, B } export function main(): number { return Mode.A * 10 + Mode.B; }", 78);
        await HasValue("""
            enum Mode { A = 7, B, C = 3, D, E = 0, F }
            export function main(): number { return Mode.C * 1000 + Mode.D * 100 + Mode.E * 10 + Mode.F; }
            """, 3401);
        await HasValue("enum Mode { A = 2147483647 } export function main(): number { return Mode.A; }", 2147483647);
        await HasValue("""
            enum Mode { A = 2147483647, B = 3, C }
            export function main(): number { return Mode.A - 2147483647 + Mode.B * 10 + Mode.C; }
            """, 34);
        await HasValue("enum Mode { A = ((1)), B } export function main(): number { return Mode.B; }", 2);
    }

    [Fact]
    public async Task RejectsUnsupportedOrdinalDeclarationsWithoutInventingValues()
    {
        foreach (string initializer in new[] { "\"x\"", "1.5", "-1", "1 + 2", "2147483648", "01", "0x1", "1_000", "1e1", "+1" })
        {
            string declaration = $"enum Mode {{ Before, Invalid = {initializer}, After }} ";
            await Rejects(declaration + "export function main(): number { return Mode.Before; }", Unsupported);
            await Rejects(declaration + "export function main(): number { return Mode.After; }", Unsupported);
        }
        foreach (string declaration in new[]
        {
            "enum Mode { Active = 2147483647, Overflow }",
            "enum Mode { Active, Active }",
            "enum Mode { Active } enum Mode { Active = 8 }",
            "public enum Mode { Active }",
            "@marker enum Mode { Active }",
            "export enum Mode { Active }",
            "enum Mode { Active } export { Mode as PublicMode };",
        })
        {
            await Rejects(declaration + " export function main(): number { return Mode.Active; }", Unsupported);
        }

        await HasValue("""
            enum Mode { Active = "text" }
            public enum Prefixed { A }
            @marker enum Decorated { A }
            function annotation(m: Mode, p: Prefixed, d: Decorated): Mode { return m; }
            export function main(): number { return 42; }
            """, 42);
        await HasValue(Mode + "export type { Mode }; export function main(): number { return Mode.Active; }", 2);
        await Rejects(Mode + "export function main() { return Mode?.Active; }", Unsupported);
        await Rejects(Mode + "export function main() { return Mode[2]; }", Unsupported);
        await Rejects(Mode + "export function main() { return Mode['Active']; }", Unsupported);
        await Rejects(Mode + "export function main() { return Mode.Missing; }", "No member 'Missing' on enum 'Mode'");
    }

    [Fact]
    public async Task HonorsLexicalShadowAndKeepsEnumTypingSeparate()
    {
        await HasValue(Mode + """
            function parameter(Mode: { Active: number }): number { return Mode.Active; }
            function local(): number { const Mode = { Active: 7 }; return Mode.Active; }
            function annotation(m: Mode): Mode { return m; }
            export function main(): number {
                const ordinary = { Active: 3 };
                const copied: number = Mode.Active;
                return parameter({Active: 24}) + local() + ordinary.Active + copied;
            }
            """, 36);
        await HasValue("enum Mode { Active = 74 } export function main(): number { return Mode.Active; }", 74);
        await HasValue(Mode + "export function main(): number { return Mode.Active; }", 2);
        await Rejects(Mode + "export function main(value: Mode) { return value.Active; }", "No member 'Active' on type 'Mode'");
        await Rejects("export function main(): number { return Mode.Active; } " + Mode, "Undefined symbol: 'Mode'");
        await Rejects(Mode + "export function main() { const alias = Mode; return alias.Active; }", Unsupported);
        await Rejects(Mode + "export function main() { return Mode; }", Unsupported);
        await Rejects(Mode + "export function main() { return typeof Mode; }", Unsupported);
        await Rejects(Mode + "export function main() { return (Mode as any).Active; }", Unsupported);
        await Rejects(Mode + "export function main() { return Object.keys(Mode); }", Unsupported);
        await Rejects(Mode + "function typed(m: Mode): Mode { return m; } export function main() { return typed(Mode.Active); }", "Argument");
        await Rejects(Mode + "export function main(): Mode { return Mode.Active; }", "return");
    }

    [Fact]
    public async Task RejectsEnumWritesWithoutChangingOrdinaryTargets()
    {
        foreach (string operation in new[]
        {
            "Mode.Active = 8;", "Mode.Active += 1;", "++Mode.Active;", "--Mode.Active;",
            "Mode.Active++;", "Mode.Active--;", "[Mode.Active] = [5];", "({ a: Mode.Active } = { a: 5 });",
            "delete Mode.Active;", "delete Mode['Active'];",
        })
        {
            await Rejects(Mode + $"export function main(): number {{ {operation} return 0; }}", "readonly enum member");
        }
        await Rejects(Mode + "export function main() { return Mode.Active(); }", "enum members are not callable");
        await Rejects(Mode + "export function main() { return Mode.Active`text`; }", "enum members are not callable");

        await HasValue(Mode + """
            export function main(): number {
                const box: { slot: number } = { slot: 1 };
                const items: number[] = [0, 0, 0];
                box.slot = Mode.Active;
                box.slot += 3;
                items[Mode.Active] = box.slot;
                return items[Mode.Active];
            }
            """, 5);
    }

    private static async Task HasValue(string source, int expected)
    {
        using var temp = new TestSource(source);
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(temp.Path).BuildAsync();
        string module = Assert.Single(runtime.ActiveGeneration!.Modules.Keys);
        Assert.Equal((double)expected, await runtime.InvokeAsync<double>(module, "main"));
    }

    private static async Task Rejects(string source, string diagnostic)
    {
        using var temp = new TestSource(source);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new TypeSharpRuntimeBuilder().AddSourceFile(temp.Path).BuildAsync());
        Assert.StartsWith("Compilation failed:", ex.Message);
        Assert.Contains(diagnostic, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class TestSource : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("numeric-enum-");
        public string Path { get; }

        public TestSource(string source)
        {
            Path = System.IO.Path.Combine(_directory.FullName, "numeric.ts");
            File.WriteAllText(Path, source);
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
