using System.Security.Cryptography;
using TypeSharp.Hosting.Compilation;
using TypeSharp.VM.Bytecode;
using Xunit;

namespace TypeSharp.Tests;

/// <summary>RT-73 helpers: run `main` of a one-module script, or compile it and fingerprint its bytecode image.</summary>
internal static class TryScript
{
    internal const string Prelude = "let log = ''; let n = 0;\n";

    internal static Task<string> Run(string source) => Rt08Harness.Run<string>(source);

    /// <summary>Source of a function `f` plus `main` returning the string result of `body`.</summary>
    internal static Task<string> RunMain(string functions, string body) =>
        Rt08Harness.Run<string>(Prelude + functions + "\nexport function main(): string { " + body + " }");

    /// <summary>Compiles `app` with full verification and returns its bytecode functions (the image path and
    /// other host details are excluded: only code, locals and constants).</summary>
    internal static BytecodeFunction[] Functions(string source)
    {
        var root = Directory.CreateTempSubdirectory("ts-rt73-");
        try
        {
            var path = Path.Combine(root.FullName, "app.ts");
            File.WriteAllText(path, source);
            var compilation = new TypeScriptCompilation(root.FullName);
            compilation.AddSourceFile(path);
            var modules = compilation.Compile();
            Assert.Empty(compilation.Diagnostics.GetErrors());
            return modules["app"].Bytecode.Functions.OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>Total instruction bytes of every function of `app`.</summary>
    internal static int CodeSize(string source) => Functions(source).Sum(f => f.Instructions.Length);

    /// <summary>Fingerprint of the generated code (names, instructions, locals, constants).</summary>
    internal static string Hash(string source)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream))
            foreach (var f in Functions(source))
            {
                w.Write(f.Name);
                w.Write(f.Instructions);
                w.Write(f.ParameterCount);
                w.Write(f.LocalCount);
                foreach (var c in f.StringConstants) w.Write(c);
                foreach (var c in f.IntegerConstants) w.Write(c);
                foreach (var c in f.DoubleConstants) w.Write(c);
            }
        return Convert.ToHexString(SHA256.HashData(stream.ToArray()))[..16];
    }
}
