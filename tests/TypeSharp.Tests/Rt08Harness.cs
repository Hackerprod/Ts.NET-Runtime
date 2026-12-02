using TypeSharp.Hosting;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Diagnostics;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Parser = TypeSharp.Syntax.Parser.Parser;

namespace TypeSharp.Tests;

/// <summary>Shared helpers for the RT-08/RT-09 typing tests: run `main` in-process or collect diagnostics.</summary>
internal static class Rt08Harness
{
    internal static Task<T> Run<T>(string source) => Run<T>(source, configure: null);

    /// <summary>Same as <see cref="Run{T}(string)"/> with the nullish-read option set explicitly (RT-55 stage 3).</summary>
    internal static Task<T> Run<T>(string source, bool throwOnNullishMemberRead) =>
        Run<T>(source, builder => builder.ThrowOnNullishMemberRead(throwOnNullishMemberRead));

    internal static async Task<T> Run<T>(string source, Action<TypeSharpRuntimeBuilder>? configure)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt08-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"), source);
            var builder = new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName);
            configure?.Invoke(builder);
            await using var runtime = await builder.BuildAsync();
            return await runtime.InvokeAsync<T>("app", "main");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Parser plus binder error messages (warnings excluded).</summary>
    internal static List<string> Errors(string source)
    {
        var parser = new Parser(new Lexer(source, "t.ts").Tokenize());
        var syntax = parser.Parse("t.ts");
        var errors = parser.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message).ToList();
        var binder = new Binder();
        binder.Bind(syntax);
        errors.AddRange(binder.Diagnostics.All.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message));
        return errors;
    }

    internal static int Warnings(string source, string text)
    {
        var parser = new Parser(new Lexer(source, "t.ts").Tokenize());
        var syntax = parser.Parse("t.ts");
        var binder = new Binder();
        binder.Bind(syntax);
        return binder.Diagnostics.All.Count(d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains(text));
    }
}
