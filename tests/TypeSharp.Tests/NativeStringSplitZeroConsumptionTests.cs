using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class NativeStringSplitZeroConsumptionTests
{
    [Theory]
    [InlineData("split_zero", "5b8505e9796ce21a1a18def39e305d9343590a4a17d2e6bcdda0e38a317f9aa9", "ZXhwb3J0IGZ1bmN0aW9uIG1haW4oKTogYW55IHsgY2xhc3MgU2VwIHsgdHJhY2U6c3RyaW5nPSIiOyB0b1N0cmluZygpOnN0cmluZyB7IHRoaXMudHJhY2U9dGhpcy50cmFjZSsicyI7IHJldHVybiAiLCI7IH0gfSBjb25zdCBzPW5ldyBTZXAoKTsgcmV0dXJuIFsiYSxiIi5zcGxpdChzLDApLHMudHJhY2VdOyB9Cg==", "[[],s:0073]")]
    public async Task RunExact(string id, string hash, string base64, string expected)
    {
        var bytes = Convert.FromBase64String(base64);
        Assert.Equal(hash, Sha(bytes));
        var temp = Path.Combine(Path.GetTempPath(), "ts343-native-string-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var path = Path.Combine(temp, id + ".ts");
        void Enter(string name) => Console.Error.WriteLine($"ENTER\t{name}");
        void Done(string name) => Console.Error.WriteLine($"PHASE\t{name}");
        try
        {
            Enter("SOURCE");
            File.WriteAllBytes(path, bytes);
            var sourceHash = Sha(File.ReadAllBytes(path));
            Assert.Equal(hash, sourceHash);
            Console.Error.WriteLine($"SOURCE\t{id}\t{sourceHash}\t{path}");
            Done("SOURCE");

            Enter("PARSE");
            var preview = new TypeScriptCompilation(temp);
            preview.AddSourceFile(path);
            preview.Parse();
            if (preview.Diagnostics.HasErrors) throw new InvalidOperationException("Preview Parse reported errors.");
            Done("PARSE");

            Enter("BIND");
            _ = preview.Bind();
            if (preview.Diagnostics.HasErrors) throw new InvalidOperationException("Preview Bind reported errors.");
            Done("BIND");

            Enter("BUILD");
            var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
            Done("BUILD");
            TsValue? result;
            try
            {
                Enter("INVOKE");
                result = runtime.Invoke("main");
                Done("INVOKE");
            }
            finally
            {
                Enter("DISPOSE");
                await runtime.DisposeAsync();
                Done("DISPOSE");
            }
            Enter("OBSERVE");
            var actual = Display(result);
            Console.Error.WriteLine($"VALUE\t{id}\t{actual}");
            Done("OBSERVE");
            Enter("ASSERT");
            Assert.Equal(expected, actual);
            Done("ASSERT");
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string Number(double n) => double.IsNaN(n) ? "NaN" : $"n:{BitConverter.DoubleToInt64Bits(n):x16}";

    private static string Display(TsValue? x) => x switch
    {
        TsArrayValue a => "[" + string.Join(",", Enumerable.Range(0, a.Value.Count).Select(i =>
            a.Value.IsHole(i) ? "H" : Display(a.Value.Get(i)))) + "]",
        TsUint8ArrayValue bytes => "b:[" + string.Join(",", Enumerable.Range(0, bytes.Length).Select(i => bytes.Get(i).ToString(CultureInfo.InvariantCulture))) + "]",
        TsBoolValue b => b.Value ? "true" : "false",
        TsInt32Value n => Number(n.Value),
        TsInt64Value n => Number(n.Value),
        TsUInt64Value n => Number(n.Value),
        TsFloat64Value n => Number(n.Value),
        TsFloat32Value n => Number(n.Value),
        TsStringValue s => "s:" + string.Concat(s.Value.Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture))),
        TsMapValue => "M",
        TsVoid => "U",
        TsNull => "null",
        _ => throw new InvalidOperationException("Unexpected carrier: " + x?.GetType().Name),
    };
}
