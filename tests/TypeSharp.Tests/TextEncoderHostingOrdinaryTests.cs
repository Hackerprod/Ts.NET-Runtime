using TypeSharp.Hosting;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class TextEncoderHostingOrdinaryTests
{
    [Fact]
    public async Task FrozenAsciiAndUnicodeUtf8()
    {
        Assert.Equal("[3,3,72,105,33]", Text(await Execute("""
            export function main() {
                const bytes = new TextEncoder().encode("Hi!");
                return JSON.stringify([bytes.length, bytes.byteLength, bytes[0], bytes[1], bytes[2]]);
            }
            """)));
        Assert.Equal("[9,9,195,169,226,130,172,240,159,152,128]", Text(await Execute("""
            export function main() {
                let encoder = new TextEncoder();
                const bytes = encoder.encode("é€😀");
                return JSON.stringify([bytes.length, bytes.byteLength, bytes[0], bytes[1], bytes[2], bytes[3], bytes[4], bytes[5], bytes[6], bytes[7], bytes[8]]);
            }
            """)));
    }

    [Fact]
    public async Task FrozenEmptyAndOmittedProduceNativeEmptyValues()
    {
        var result = Assert.IsType<TsArrayValue>(await Execute("""
            export function main() {
                const encoder = new TextEncoder();
                const explicit = encoder.encode("");
                const omitted = encoder.encode();
                return [explicit, omitted, JSON.stringify([explicit.length, explicit.byteLength]),
                    JSON.stringify([omitted.length, omitted.byteLength])];
            }
            """)).Value;
        var explicitEmpty = Assert.IsType<TsUint8ArrayValue>(result.Get(0));
        var omittedEmpty = Assert.IsType<TsUint8ArrayValue>(result.Get(1));
        Assert.Empty(explicitEmpty.Value);
        Assert.Empty(omittedEmpty.Value);
        Assert.NotSame(explicitEmpty, omittedEmpty);
        Assert.NotSame(explicitEmpty.Value, omittedEmpty.Value);
        Assert.Equal("[0,0]", Text(result.Get(2)));
        Assert.Equal("[0,0]", Text(result.Get(3)));
    }

    [Fact]
    public async Task FrozenConcreteByteViewAndLexicalClassControls()
    {
        foreach (string initializer in new[] { "new Uint8Array([72, 105, 33])", "new TextEncoder().encode(\"Hi!\")" })
        {
            var result = Assert.IsType<TsArrayValue>(await Execute($$"""
                export function main() {
                    const bytes = {{initializer}};
                    const part = bytes.subarray(1);
                    part[0] = 300;
                    return [bytes, part, JSON.stringify([bytes.length, bytes.byteLength, bytes[0], bytes[1], bytes[2], part[0]])];
                }
                """)).Value;
            var root = Assert.IsType<TsUint8ArrayValue>(result.Get(0));
            var view = Assert.IsType<TsUint8ArrayValue>(result.Get(1));
            Assert.Equal<byte>([72, 44, 33], root.Value);
            Assert.Equal<byte>([44, 33], view.Value);
            Assert.Equal("[3,3,72,44,33,44]", Text(result.Get(2)));
        }
        Assert.Equal("local:Hi!", Text(await Execute("""
            class TextEncoder {
                encode(text) { return "local:" + text; }
            }
            export function main() {
                return new TextEncoder().encode("Hi!");
            }
            """)));
    }

    [Fact]
    public async Task IndependentCallsDoNotShareWritableBacking()
    {
        var result = Assert.IsType<TsArrayValue>(await Execute("""
            export function main() {
                const encoder = new TextEncoder();
                const first = encoder.encode("é");
                const second = encoder.encode("é");
                first[0] = 300;
                return [first, second];
            }
            """)).Value;
        var first = Assert.IsType<TsUint8ArrayValue>(result.Get(0));
        var second = Assert.IsType<TsUint8ArrayValue>(result.Get(1));
        Assert.NotSame(first.Value, second.Value);
        Assert.Equal<byte>([44, 169], first.Value);
        Assert.Equal<byte>([195, 169], second.Value);
    }

    private static string Text(TsValue? value) => Assert.IsType<TsStringValue>(value).Value;

    private static async Task<TsValue?> Execute(string source)
    {
        var directory = Directory.CreateTempSubdirectory("text-encoder-ordinary-");
        try
        {
            string file = Path.Combine(directory.FullName, "input.ts");
            File.WriteAllText(file, source);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(file).BuildAsync();
            return runtime.Invoke("main");
        }
        finally { directory.Delete(recursive: true); }
    }
}
