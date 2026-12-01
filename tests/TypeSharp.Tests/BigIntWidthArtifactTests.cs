using System.Numerics;
using TypeSharp.Hosting;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class BigIntWidthArtifactTests
{
    [Fact]
    public async Task VerifiedSourceFreeStaticsKeepRealCallableSelection()
    {
        string directory = Path.Combine(Path.GetTempPath(), "bigint_width_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "convert.ts");
            await File.WriteAllTextAsync(source, """
                export function main(input: any): bigint {
                    const b = BigInt;
                    const f = b["asIntN"];
                    return f(8, input);
                }
                """);
            using var wire = new MemoryStream();
            await using (var build = await new TypeSharpRuntimeBuilder().AddSourceFile(source).BuildAsync())
            {
                BytecodeModule image = build.ActiveGeneration!.Modules["convert"].Bytecode;
                Assert.Contains(image.Functions.SelectMany(f => f.StringConstants), v => v == "<native BigInt value>");
                BytecodeSerializer.Serialize(wire, image);
            }
            File.Delete(source);
            wire.Position = 0;
            var restored = BytecodeSerializer.Deserialize(wire);
            BytecodeVerifier.Verify(restored);
            Assert.Equal(wire.Length, wire.Position);
            for (int run = 0; run < 2; run++)
            {
                await using var runtime = await new TypeSharpRuntimeBuilder().BuildAsync();
                runtime.Modules.Register(source, new TsModule("convert", source, restored, runtime.Modules.NextGenerationId()));
                runtime.InitializeGeneration();
                Assert.False(File.Exists(source));
                for (int warm = 0; warm < 3; warm++)
                    Assert.Equal(new BigInteger(-1),
                        Assert.IsType<TsBigIntValue>(runtime.Invoke("main", [TsValue.FromString("255")])).Value);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LinkedImportsKeepManagedBigIntNamesAndCanonicalNativeValuesSeparate()
    {
        string directory = Path.Combine(Path.GetTempPath(), "bigint_link_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var library = Path.Combine(directory, "library.ts");
            var consumer = Path.Combine(directory, "consumer.ts");
            await File.WriteAllTextAsync(library, """
                export function narrow(w: any, x: any): bigint {
                    const b = BigInt;
                    return b.asIntN(w, x);
                }
                export function managed(x: number): number {
                    function BigInt(v: number): number { return v + 12; }
                    const f = BigInt;
                    return f(x) + BigInt(1) - 13;
                }
                """);
            await File.WriteAllTextAsync(consumer, """
                import { narrow, managed } from "./library";
                export function main(): string {
                    return String(narrow(8, BigInt("255"))) + "|" + String(managed(3));
                }
                """);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(consumer).AddSourceFile(library).BuildAsync();
            for (int warm = 0; warm < 3; warm++)
                Assert.Equal("-1|15", await runtime.InvokeAsync<string>("consumer", "main"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
