using System.Buffers.Binary;
using System.Security.Cryptography;
using TypeSharp.Hosting.Compilation;
using TypeSharp.VM.Bytecode;
using Xunit;

namespace TypeSharp.Tests;

/// <summary>
/// RT-52: only `any` (and Generator/Iterable/IterableIterator/Iterator-annotated) for...of sources take the lazy path
/// (IterOp, image v23). Arrays, strings, Map, Set, typed arrays and the rest keep the snapshot lowering (IterableValues)
/// byte for byte and stay at the old image version. The expected SHA-256 prefixes were taken from the images produced
/// at baf4a23 (before RT-52); SKYNET GC 570 bytecode hashes are identical as well.
/// </summary>
public sealed class LazyForOfShapeTests
{
    private static byte[] Image(string source)
    {
        var root = Directory.CreateTempSubdirectory("ts-rt52-");
        try
        {
            var path = Path.Combine(root.FullName, "app.ts");
            File.WriteAllText(path, source);
            var compilation = new TypeScriptCompilation(root.FullName);
            compilation.AddSourceFile(path);
            var modules = compilation.Compile();
            Assert.Empty(compilation.Diagnostics.GetErrors());
            using var stream = new MemoryStream();
            BytecodeSerializer.Serialize(stream, modules["app"].Bytecode);
            return stream.ToArray();
        }
        finally { root.Delete(recursive: true); }
    }

    private static int Version(byte[] image) => BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(4, 4));

    // Hash of the instruction streams only: constants and names may embed the (machine specific) source path.
    private static string Hash(byte[] image)
    {
        using var sha = SHA256.Create();
        foreach (var function in BytecodeSerializer.Deserialize(new MemoryStream(image)).Functions)
            sha.TransformBlock(function.Instructions, 0, function.Instructions.Length, null, 0);
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexString(sha.Hash!)[..16];
    }

    private static bool Contains(byte[] image, byte opcode)
    {
        var module = BytecodeSerializer.Deserialize(new MemoryStream(image));
        foreach (var function in module.Functions)
            for (int at = 0; at < function.Instructions.Length; at += OpcodeFormats.InstructionSize(function.Instructions[at]))
                if (function.Instructions[at] == opcode) return true;
        return false;
    }

    [Theory]
    [InlineData("export function main(): number { const a: number[] = [1, 2]; let s = 0; for (const v of a) { s += v; } return s; }", "E4D3ABD11B97B7AB")]
    [InlineData("export function main(): string { const t: string = 'ab'; let s = ''; for (const c of t) { s += c; } return s; }", "FD16033989426745")]
    [InlineData("export function main(): number { const m = new Map<string, number>(); let s = 0; for (const [k, v] of m) { s += v; } return s; }", "B754C77B7F34B9FB")]
    [InlineData("export function main(): number { const m = new Set<number>(); let s = 0; for (const v of m) { s += v; } return s; }", "35BFEB8BB6DDA439")]
    [InlineData("export function main(): number { const u = new Uint8Array(2); let s = 0; for (const b of u) { s += b; } return s; }", "4A71EF8FD7AF4625")]
    [InlineData("export function main(): number { const o = { a: 1 }; let s = 0; for (const [k, v] of Object.entries(o)) { s += v; } return s; }", "B9D81FDF2949FC47")]
    [InlineData("export function main(): number { let s = 0; for (const v of [1, 2, 3]) { s += v; } return s; }", "BD931A9980CA64A4")]
    public void StaticallyTypedSourcesKeepTheSnapshotLoweringByteForByte(string source, string baselineHash)
    {
        var image = Image(source);
        Assert.NotEqual(23, Version(image));
        Assert.False(BytecodeVerifier.HasIterExtension(BytecodeSerializer.Deserialize(new MemoryStream(image))));
        Assert.True(Contains(image, Opcodes.IterableValues));
        Assert.Equal(baselineHash, Hash(image));
    }

    [Theory]
    [InlineData("export function main(): number { const a: any = [1, 2]; let s = 0; for (const v of a) { s += v; } return s; }")]
    [InlineData("function* g(): any { yield 1; }\nexport function main(): number { let s = 0; for (const v of g()) { s += v; } return s; }")]
    [InlineData("function f(it: Generator<number>): number { let s = 0; for (const v of it) { s += v; } return s; }\nexport function main(): number { return 0; }")]
    [InlineData("function f(it: Iterable<number>): number { let s = 0; for (const v of it) { s += v; } return s; }\nexport function main(): number { return 0; }")]
    public void AnyAndGeneratorAnnotatedSourcesUseTheLazyLoopAndVersion23(string source)
    {
        var image = Image(source);
        Assert.Equal(23, Version(image));
        Assert.True(BytecodeVerifier.HasIterExtension(BytecodeSerializer.Deserialize(new MemoryStream(image))));
        Assert.False(Contains(image, Opcodes.IterableValues));
    }

    [Fact]
    public void ProgramsWithoutForOfKeepTheirVersion() =>
        Assert.Equal(2, Version(Image("export function main(): number { let s = 0; for (let i = 0; i < 3; i++) { s += i; } return s; }")));
}
