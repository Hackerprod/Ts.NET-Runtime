using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace TypeSharp.Tests;

[CollectionDefinition("CLI watch arguments", DisableParallelization = true)]
public sealed class CliWatchArgumentsCollection { }

[Collection("CLI watch arguments")]
public sealed class CliWatchArgumentsTests
{
    private const string Usage = "Usage: typesharp --watch <directory>";
    private const string Script = """export function main(): string { return "ok"; }""";

    [Fact]
    public async Task BareWatchReportsUsage() =>
        await VerifyAsync(["--watch"], 1, Usage);

    [Fact]
    public async Task MissingWatchDirectoryReportsOperand() =>
        await VerifyAsync(["--watch", "./absent"], 1, "Error: Watch directory does not exist: ./absent");

    [Fact]
    public async Task RegularFileIsNotAWatchDirectory() =>
        await VerifyAsync(["--watch", "./echo.ts"], 1, "Error: Watch directory does not exist: ./echo.ts");

    [Fact]
    public async Task ExtraWatchOperandReportsUsageBeforeCheckingDirectory() =>
        await VerifyAsync(["--watch", "./absent", "extra"], 1, Usage);

    [Fact]
    public async Task NoArgumentsStillPrintHelp() =>
        await VerifyAsync([], 0, null,
            "Usage: typesharp <file.ts> [function] [args...]",
            "       typesharp --watch <directory>",
            "       Function arguments are passed as strings.");

    [Fact]
    public async Task OrdinaryFileStillExecutesImplicitMain() =>
        await VerifyAsync(["echo.ts"], 0, null, "Executing echo.ts -> main...", "Result: ok");

    // RT-55 stage 3: the CLI is strict (TypeError on nullish reads) unless `--lenient-reads` leads the arguments.
    [Fact]
    public async Task NullishReadIsATypeErrorByDefault() =>
        await VerifyAsync(["nullish.ts"], 1, "Error: Cannot read properties of undefined (reading 'x')",
            ["Executing nullish.ts -> main..."], NullishScript);

    [Fact]
    public async Task LenientReadsFlagRestoresNullReads() =>
        await VerifyAsync(["--lenient-reads", "nullish.ts"], 0, null,
            ["Executing nullish.ts -> main...", "Result: null"], NullishScript);

    [Fact]
    public async Task LenientReadsFlagAloneStillPrintsHelp() =>
        await VerifyAsync(["--lenient-reads"], 0, null,
            "Usage: typesharp <file.ts> [function] [args...]",
            "       typesharp --watch <directory>",
            "       Function arguments are passed as strings.");

    private const string NullishScript = "export function main(): any { const o: any = undefined; return o.x; }";

    private static Task VerifyAsync(string[] args, int expectedExitCode, string? error, string[] output, string script) =>
        VerifyAsync(args, expectedExitCode, error, output, script, scriptName: "nullish.ts");

    private static Task VerifyAsync(string[] args, int expectedExitCode, string? error, params string[] output) =>
        VerifyAsync(args, expectedExitCode, error, output, Script, scriptName: "echo.ts");

    private static async Task VerifyAsync(string[] args, int expectedExitCode, string? error, string[] output, string script, string scriptName)
    {
        var fixture = Directory.CreateTempSubdirectory("typesharp-cli-watch-");
        try
        {
            File.WriteAllText(Path.Combine(fixture.FullName, scriptName), script);
            var previousDirectory = Directory.GetCurrentDirectory();
            var previousOut = Console.Out;
            var previousError = Console.Error;
            var previousExitCode = Environment.ExitCode;
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exitCode;
            try
            {
                Directory.SetCurrentDirectory(fixture.FullName);
                Console.SetOut(stdout);
                Console.SetError(stderr);
                Environment.ExitCode = 0;
                await TypeSharp.Hosting.Program.Main(args);
                exitCode = Environment.ExitCode;
            }
            finally
            {
                Directory.SetCurrentDirectory(previousDirectory);
                Console.SetOut(previousOut);
                Console.SetError(previousError);
                Environment.ExitCode = previousExitCode;
            }

            string nl = Environment.NewLine;
            string banner = "TypeSharp Runtime v0.1.0" + nl + "========================" + nl;
            Assert.Equal(error is null ? "" : error + nl, stderr.ToString());
            Assert.Equal(banner + (output.Length == 0 ? "" : string.Join(nl, output) + nl), stdout.ToString());
            Assert.Equal(expectedExitCode, exitCode);
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }
}
