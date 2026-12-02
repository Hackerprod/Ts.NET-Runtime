using System.Buffers.Binary;
using System.Text.Json;
using TypeSharp.Hosting;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class NativeStringBoxTests
{
    [Theory]
    [InlineData("05-coercion.ts", "[\"asTV\",\"Z\",\"2\"]")]
    [InlineData("14-property-write.ts", "[3,\"x\",\"z\",\"Q\",1]")]
    [InlineData("23-utf16.ts", "[4,\"A\",\"Z\",undefined,55357,56832,undefined,\"A\",undefined]")]
    [InlineData("30-arguments-erased.ts", "[0,9,4,2,4,1]")]
    [InlineData("34-constructor-failed-conversion.ts", "[\"TypeError\"]")]
    [InlineData("35-constructor-trace.ts", "[\"ABC\",1,\"A\"]")]
    [InlineData("42-constructor-spread-empty.ts", "[0,9]")]
    [InlineData("44-order-callee.ts", "[\"Q\",\"next\",\"RKP\"]")]
    [InlineData("50-optional.ts", "[undefined,\"Q\",undefined,\"KP\"]")]
    [InlineData("annotations.ts", "[\"object\",1,\"Q\",\"Q\",\"P\"]")]
    [InlineData("canonical-own.ts", "[[\"4\",\"42\",\"42\",42],\"2\",\"42\",\"42\",42]")]
    [InlineData("detach.ts", "\"tv\"")]
    [InlineData("expando.ts", "[\"RA\",\"oldQ\",\"newQ\"]")]
    [InlineData("hooks.ts", "[\"Q\",\"Qmanaged\",\"Q\",\"short\",\"original\",true]")]
    [InlineData("large-index.ts", "[5,6,undefined,\"Q\",undefined]")]
    [InlineData("box-call-targets.ts", "[\"amauan\",\"TypeErrorTypeErrorTypeError\"]")]
    [InlineData("parenthesized.ts", "[\"object\",\"Q\",1]")]
    [InlineData("type-shadow.ts", "[\"primitive\",\"object\",\"Q\",1]")]
    public async Task OracleFixtureAndWarmCache(string name, string expected)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "NativeStringBoxes", name);
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
        var compiled = Assert.Single(runtime.ActiveGeneration!.Modules).Value.Bytecode;
        using var cache = new MemoryStream();
        BytecodeSerializer.Serialize(cache, compiled);
        var bytes = cache.ToArray();
        // This fixture alone includes a dynamic direct index key; the
        // box still uses its legacy lane inside the ordinary-index envelope.
        if (name == "14-property-write.ts")
        {
            Assert.Equal(14, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)));
            Assert.Equal(10, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8)));
        }
        else if (name == "hooks.ts")
        {
            // This fixture emits a direct delete in a callback. The boxed receiver
            // still takes the legacy runtime path. Preserve the original envelope
            // assertion separately on genuine stock bytes of this exact source.
            Gc01Wire.AssertMarkers(bytes, 17, 15, 10, 7);
            Gc01Wire.AssertPlus(compiled, 1, "good");
            var stockHooks = Gc01Wire.ReadStock("hooks", File.ReadAllBytes(path), 15, 10, 7);
            Assert.Equal(expected, Show(new Interpreter().Execute(stockHooks, "main")));
            var original = File.ReadAllBytes(Path.ChangeExtension(path, null) + "-legacy.tsc");
            Assert.Equal(10, BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(4)));
            using var stockCache = new MemoryStream(original);
            var stock = BytecodeSerializer.Deserialize(stockCache);
            Assert.Equal(stockCache.Length, stockCache.Position);
            using var rewritten = new MemoryStream();
            BytecodeSerializer.Serialize(rewritten, stock);
            Assert.Equal(original, rewritten.ToArray());
            Assert.Equal(expected, Show(new Interpreter().Execute(stock, "main")));
        }
        else if (name == "expando.ts")
        {
            Gc01Wire.AssertMarkers(bytes, 17, 10, 2);
            Gc01Wire.AssertPlus(compiled, 2, "old", "next");
            var stockExpando = Gc01Wire.ReadStock("expando", File.ReadAllBytes(path), 10, 2);
            Assert.Equal(expected, Show(new Interpreter().Execute(stockExpando, "main")));
        }
        else
            Assert.Equal(10, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)));
        cache.Position = 0;
        var warmed = BytecodeSerializer.Deserialize(cache);
        if (name is "hooks.ts" or "expando.ts")
        {
            Assert.Equal(cache.Length, cache.Position);
            Assert.Equal(bytes, Gc01Wire.Bytes(warmed));
        }
        Assert.Equal(expected, Show(new Interpreter().Execute(warmed, "main")));
    }

    // RT-11: `nil?.extra(arg())` on a null receiver short-circuits (it used to throw "Function 'extra' not found"
    // after evaluating the argument). A present receiver without the member still fails the ordinary way.
    [Theory]
    [InlineData("missing.ts", "\"amauan\"")]
    [InlineData("nonbox-nullish-optional.ts", "[\"\",undefined]")]
    public async Task OptionalCallOnNullReceiverShortCircuits(string name, string expected)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "NativeStringBoxes", name);
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
    }

    [Theory]
    [InlineData("charAt", "1", "\"b\"")]
    [InlineData("charCodeAt", "1", "98")]
    [InlineData("codePointAt", "1", "98")]
    [InlineData("at", "1", "\"b\"")]
    [InlineData("toUpperCase", "", "\"ABC\"")]
    [InlineData("toLowerCase", "", "\"abc\"")]
    [InlineData("trim", "", "\"abc\"")]
    [InlineData("trimStart", "", "\"abc\"")]
    [InlineData("trimEnd", "", "\"abc\"")]
    [InlineData("substring", "1,2", "\"b\"")]
    [InlineData("slice", "1,2", "\"b\"")]
    [InlineData("repeat", "2", "\"abcabc\"")]
    [InlineData("concat", "\"z\"", "\"abcz\"")]
    [InlineData("includes", "\"b\"", "true")]
    [InlineData("startsWith", "\"a\"", "true")]
    [InlineData("endsWith", "\"c\"", "true")]
    [InlineData("indexOf", "\"b\"", "1")]
    [InlineData("lastIndexOf", "\"b\"", "1")]
    [InlineData("replace", "\"b\",\"z\"", "\"azc\"")]
    [InlineData("replaceAll", "\"b\",\"z\"", "\"azc\"")]
    [InlineData("padStart", "4,\"z\"", "\"zabc\"")]
    [InlineData("padEnd", "4,\"z\"", "\"abcz\"")]
    [InlineData("split", "\"b\"", "[\"a\",\"c\"]")]
    [InlineData("valueOf", "", "\"abc\"")]
    [InlineData("toString", "", "\"abc\"")]
    public async Task AllRepresentedSelectorsUseCapturedReceiver(string selector, string arguments, string expected)
    {
        var dir = Directory.CreateTempSubdirectory("typesharp-string-box-");
        try
        {
            var path = Path.Combine(dir.FullName, "entry.ts");
            var expressions = new List<string>();
            foreach (string b in new[] { "inferred", "annotated", "erased" })
            {
                expressions.AddRange([
                    $"{b}.{selector}({arguments})",
                    $"{b}[\"{selector}\"]({arguments})",
                    $"{b}[key]({arguments})",
                    $"{b}[singleton]({arguments})",
                    $"{b}.{selector}(...packed)",
                    $"{b}[\"{selector}\"](...packed)",
                    $"{b}[key](...packed)",
                ]);
            }
            await File.WriteAllTextAsync(path, $$"""
                export function main(): any {
                    const inferred = new String("abc");
                    const annotated: String = new String("abc");
                    const erased: any = new String("abc");
                    const key: string = "{{selector}}";
                    const singleton: "{{selector}}" = "{{selector}}";
                    const packed: any[] = [{{arguments}}];
                    return [{{string.Join(",", expressions)}}];
                }
                """);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
            Assert.Equal("[" + string.Join(",", Enumerable.Repeat(expected, expressions.Count)) + "]", Show(runtime.Invoke("main")));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private static string Show(TsValue? value) => value switch
    {
        TsArrayValue a => "[" + string.Join(",", Enumerable.Range(0, a.Value.Count).Select(i => Show(a.Value.Get(i)))) + "]",
        TsStringValue text => JsonSerializer.Serialize(text.Value),
        TsBoolValue boolean => boolean.Value ? "true" : "false",
        TsVoid => "undefined",
        TsNull => "null",
        _ => value?.ToString() ?? "<null>",
    };
}
