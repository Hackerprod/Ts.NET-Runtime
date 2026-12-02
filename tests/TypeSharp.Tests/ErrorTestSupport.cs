using TypeSharp.Hosting;
using Xunit;

namespace TypeSharp.Tests;

// RT-12 b-d: multi-file hosting helper shared by the Error / instanceof tests.
internal static class ErrorTestSupport
{
    internal static async Task<TypeSharpRuntime> BuildAsync(params (string Name, string Source)[] files)
    {
        var dir = Directory.CreateTempSubdirectory("ts-rt12-");
        try
        {
            foreach (var (name, source) in files)
            {
                var path = Path.Combine(dir.FullName, name.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, source);
            }
            return await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName).BuildAsync();
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    internal static async Task<string> RunAsync(params (string Name, string Source)[] files)
    {
        await using var runtime = await BuildAsync(files);
        return await runtime.InvokeAsync<string>("app", "run");
    }

    // The compile/link failure text, or null when the program builds.
    internal static async Task<string?> BuildErrorAsync(params (string Name, string Source)[] files)
    {
        try
        {
            await using var runtime = await BuildAsync(files);
            return null;
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }
}
