using TypeSharp.Hosting;
using TypeSharp.VM.Memory;

namespace TypeSharp.Hosting;

public static class Program
{
    public static async Task Main(string[] args)
    {
        Console.WriteLine("TypeSharp Runtime v0.1.0");
        Console.WriteLine("========================");

        // RT-55 stage 3: `--lenient-reads` (leading option) turns ThrowOnNullishMemberRead off, see docs/null-reads.md.
        bool throwOnNullishRead = true;
        while (args.Length > 0 && args[0] == "--lenient-reads")
        {
            throwOnNullishRead = false;
            args = args.Skip(1).ToArray();
        }

        if (args.Length == 0)
        {
            Console.WriteLine("Usage: typesharp <file.ts> [function] [args...]");
            Console.WriteLine("       typesharp --watch <directory>");
            Console.WriteLine("       Function arguments are passed as strings.");
            return;
        }

        if (args[0] == "--watch")
        {
            if (args.Length != 2)
            {
                Console.Error.WriteLine("Usage: typesharp --watch <directory>");
                Environment.ExitCode = 1;
                return;
            }

            if (!Directory.Exists(args[1]))
            {
                Console.Error.WriteLine($"Error: Watch directory does not exist: {args[1]}");
                Environment.ExitCode = 1;
                return;
            }

            await RunWatchMode(args[1], throwOnNullishRead);
        }
        else
        {
            await RunFile(args[0], args.Skip(1).ToArray(), throwOnNullishRead);
        }
    }

    private static async Task RunFile(string filePath, string[] args, bool throwOnNullishRead)
    {
        try
        {
            var builder = new TypeSharpRuntimeBuilder()
                .ThrowOnNullishMemberRead(throwOnNullishRead)
                .ConfigureLimits(options =>
                {
                    options.ExecutionTimeout = TimeSpan.FromSeconds(30);
                    options.MaximumInstructions = 10_000_000;
                    options.MaximumMemoryBytes = 64 * 1024 * 1024;
                });

            await using var runtime = await builder
                .AddSourceFile(filePath)
                .BuildAsync();

            string entryFunction = args.Length > 0 ? args[0] : "main";

            var module = await runtime.ImportAsync(Path.GetFileNameWithoutExtension(filePath));

            Console.WriteLine($"Executing {filePath} -> {entryFunction}...");

            var functionArgs = args.Length > 1 ? args.Skip(1).Select(TsValue.FromString).ToArray() : null;
            var result = runtime.Invoke(entryFunction, functionArgs);
            Console.WriteLine($"Result: {result}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            Environment.ExitCode = 1;
        }
    }

    private static async Task RunWatchMode(string directory, bool throwOnNullishRead)
    {
        Console.WriteLine($"Watching {directory} for changes...");

        var builder = new TypeSharpRuntimeBuilder()
            .AddSourceDirectory(directory)
            .ThrowOnNullishMemberRead(throwOnNullishRead)
            .EnableHotReload();

        await using var runtime = await builder.BuildAsync();

        var hotReload = new HotReload.HotReloadService(runtime);
        hotReload.ModuleReloaded += (s, e) =>
        {
            Console.WriteLine($"[HotReload] Module '{e.ModuleName}' reloaded (gen {e.NewGenerationId})");
        };

        hotReload.StartWatching(directory);

        Console.WriteLine("Press Ctrl+C to stop...");
        var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (s, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            await Task.Delay(Timeout.Infinite, cts.Token);
        }
        catch (OperationCanceledException) { }

        hotReload.StopWatching();
    }
}
