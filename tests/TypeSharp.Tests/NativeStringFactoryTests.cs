using System.Security.Cryptography;
using System.Text.Json;
using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class NativeStringFactoryTests
{
    // These TS files are also run directly by Node on the identical bytes.
    [Theory]
    [InlineData("bigint.ts", "862d0d98db891fdb7f6de5ff4d4a43bbcf1e460d4d03d7a7f54b7261694d0b26", "[\"TypeError\",\"TypeError\"]")]
    [InlineData("bits-binary64.ts", "f5992106897cb19f1732b2934240af4ffe1078cc963663972d2e1feccefa8717", "[\"string\",\"string\",[65,0,55296,56320,65534,65471,65,0,1,1,0],[57343,56319,55296,56320,56319,57343],65536,1114111,[1,0,0,0,66,67,0],\"RangeError\"]")]
    [InlineData("char-binary64.ts", "f96c086b507fd168d55901e607eae2490569dcfbd3834a3ad66e9fcd567c705e", "[0,8,65,0,65535,65535,1,65,55357,56832,128512]")]
    [InlineData("char-primitive.ts", "9d4b5294386217e33229ea4af0e4742e57d3780dbbad1a1d678ade979b327296", "[8,66,0,1,0,67,0,0,0]")]
    [InlineData("erased-call.ts", "047fc16ed7182f976aa450c14cd61d02e583ae858f2d405fea524795c5c959bf", "\"A\"")]
    [InlineData("erased-read.ts", "67842993e017af11668b8e6d90b93480e03ea93abc8eab82da4612f156dc5b51", "[\"function\",\"function\",\"function\",true,false]")]
    [InlineData("hooks-represented.ts", "695209dac3c1328ed5be9a3c9a5ac95623c0db8e1270f7e101c9513a97a8a04d", "[\"AB\",\"AB\",\"trvtreeevtbgg\",true,\"TypeError\",\"TypeError\",\"C\"]")]
    [InlineData("managed-site.ts", "1b4a6f8d08450e093c7e539bba6ee1bd6d6365650cd2a876768cfc50391bc15f", "[72,72,\"A\",72,74,74,\"B\",74]")]
    [InlineData("point-abrupt.ts", "2eade4a12d85fed056b541aa924e1385e8b26f3630cbf4cac893044a4fc629fd", "[\"chosen\",\"12\",\"chosen\",\"12\"]")]
    [InlineData("point-range.ts", "02e94be0ead31c938a10b85509b9fc7633ff91b81c2a855ee04e39b987f75f6e", "[0,\"RangeError\",\"RangeError\",\"RangeError\",\"RangeError\",\"RangeError\",\"RangeError\",\"RangeError\",\"RangeError\",65,0,1]")]
    [InlineData("point.ts", "fc9ff64b4f4f068e972269883f66524a9abc43d71bc4a580e0a238dcfac11662", "[0,8,55296,55296,56320,65536,56320,1114111]")]
    [InlineData("routes.ts", "cb102432bd958cafcc8b4b10baa311d6102de4c1f2b386782cf196295ea2549c", "[true,false,true,\"B\",\"D\",\"A\",66,\"A\",\"A\",66,76,\"undefined\",\"undefined\",\"ABCDE\",\"ABCDE\",\"\",\"\"]")]
    [InlineData("spread.ts", "c5637a30fa21ce745c9cd27e5ddcfda36e7d7ee28867c3fa9473ae179a879ace", "[\"AB\",\"AB\"]")]
    [InlineData("optional-selected.ts", "f2a59c1328a62b9f7d4e4e94c6063f2955495d139bd9267538b4b4dddff0b5e6", "[\"A\",\"A\",\"B\",2]")]
    public async Task NodeOracleSourceThroughHosting(string name, string sha256, string expected)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "NativeStringFactories", name);
        Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant());
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
    }

    [Fact]
    public async Task CachedImagesAndOrdinaryLinkedGenerationsPreserveFactoryIdentity()
    {
        using var dir = new TempSource();
        var left = dir.Write("left", """
            function local(n: number) { return n + 1; }
            export function leftMain() {
                const ordinary = local;
                const factory = String.fromCharCode;
                return [factory(ordinary(64)), factory, "<native String value>"];
            }
            """);
        var right = dir.Write("right", """
            function local(n: number) { return n + 2; }
            export function rightMain() {
                const ordinary = local;
                const root: any = String;
                const factory: any = root["fromCharCode"];
                return [factory(ordinary(64)), factory, "<native String value>"];
            }
            """);
        var first = Compile(left);
        var second = Compile(right);
        var native = new Interpreter();
        var l = Assert.IsType<TsArrayValue>(native.Execute(Reload(first), "leftMain"));
        var r = Assert.IsType<TsArrayValue>(native.Execute(Reload(second), "rightMain"));
        Check(l, r);
        await using var hosting = await new TypeSharpRuntimeBuilder().AddSourceFile(left).AddSourceFile(right).BuildAsync();
        var a = Assert.IsType<TsArrayValue>(hosting.Invoke("leftMain"));
        var b = Assert.IsType<TsArrayValue>(hosting.Invoke("rightMain"));
        Check(a, b);
        Assert.Same(l.Value.Get(1), a.Value.Get(1));

        static void Check(TsArrayValue left, TsArrayValue right)
        {
            Assert.Equal("A", Assert.IsType<TsStringValue>(left.Value.Get(0)).Value);
            Assert.Equal("B", Assert.IsType<TsStringValue>(right.Value.Get(0)).Value);
            Assert.IsType<TsFunctionValue>(left.Value.Get(1));
            Assert.Same(left.Value.Get(1), right.Value.Get(1));
            Assert.Equal("<native String value>", Assert.IsType<TsStringValue>(left.Value.Get(2)).Value);
            Assert.Equal("<native String value>", Assert.IsType<TsStringValue>(right.Value.Get(2)).Value);
        }
    }

    [Fact]
    public void NameOnlyHostValuesCannotAcquireOrInvokeFactories()
    {
        using var dir = new TempSource();
        var module = Compile(dir.Write("host", """
            export function check(x: any, fake: any) {
                const literal: any = "<native String value>";
                const c = String.fromCharCode;
                const p = String.fromCodePoint;
                return [typeof x.fromCharCode, typeof x["fromCodePoint"], (c as any) === fake,
                        c === String.fromCharCode, (c as any) === p, typeof literal.fromCharCode];
            }
            export function call(x: any) { return x(65); }
            export function load() { return String.fromCharCode; }
            """));
        var vm = new Interpreter();
        var factory = Assert.IsType<TsFunctionValue>(vm.Execute(module, "load"));
        var fake = new TsFunctionValue(factory.FunctionName);
        Assert.False(Builtins.TryGet(fake.FunctionName, out _));
        Assert.False(Builtins.TryGet(BytecodeModule.NativeStringValueOperand, out _));
        Assert.Equal("[\"undefined\",\"undefined\",false,true,false,\"undefined\"]",
            Show(vm.Execute(module, "check", [new TsFunctionValue("String"), fake])));
        Assert.Throws<InvalidOperationException>(() => vm.Execute(module, "call", [fake]));
        vm.RegisterHostFunction(fake.FunctionName, (_, _) => TsValue.FromString("ordinary host"));
        Assert.Equal("ordinary host", Assert.IsType<TsStringValue>(vm.Execute(module, "call", [fake])).Value);
        Assert.Equal("A", Assert.IsType<TsStringValue>(vm.Execute(module, "call", [factory])).Value);
    }

    [Fact]
    public void ForeignAndDisposedObjectsDoNotSupplyLiveFactoryProof()
    {
        using var dir = new TempSource();
        var module = Compile(dir.Write("brand", """
            class Local { valueOf(): number { return 65; } }
            export function operand() { return new Local(); }
            export function factory(x: any) { return String.fromCharCode(x).charCodeAt(0); }
            """));
        var owner = new Interpreter();
        using var ownContext = owner.CreateContext();
        var owned = Assert.IsType<TsObjectValue>(owner.Execute(module, "operand", context: ownContext));
        Assert.Equal("65", Show(owner.Execute(module, "factory", [owned], ownContext)));
        var other = new Interpreter();
        using var otherContext = other.CreateContext();
        Assert.Equal("0", Show(other.Execute(module, "factory", [owned], otherContext)));
        Assert.Equal("0", Show(owner.Execute(Reload(module), "factory", [owned], ownContext)));
        ownContext.Dispose();
        Assert.Equal("0", Show(other.Execute(module, "factory", [owned], otherContext)));
    }

    [Theory]
    [InlineData(2000L, 100000L, "Execution limit exceeded")]
    [InlineData(100000L, 3000L, "Memory limit exceeded while coercing String")]
    public void BoundedFactoryStorageAndWorkReleaseOnHostLimit(long steps, long bytes, string message)
    {
        using var dir = new TempSource();
        string args = string.Join(",", Enumerable.Repeat("0x10ffff", 1400));
        var module = Compile(dir.Write("budget", $$"""
            export function big() { return String.fromCodePoint({{args}}); }
            export function healthy() { return String.fromCharCode(90); }
            """));
        var limits = new VMRuntimeLimits { MaximumInstructions = steps, MaximumMemoryBytes = bytes };
        var vm = new Interpreter(limits);
        using var context = vm.CreateContext();
        var error = Assert.Throws<InvalidOperationException>(() => vm.Execute(module, "big", context: context));
        Assert.StartsWith(message, error.Message);
        Assert.Equal(0, context.PendingNativeStringBytes);
        context.InstructionCount = 0;
        Assert.Equal("Z", Assert.IsType<TsStringValue>(vm.Execute(module, "healthy", context: context)).Value);
        Assert.Equal(0, context.PendingNativeStringBytes);
    }

    [Fact]
    public void FirstInvalidCodePointWinsBeforeStorageForFutureUnits()
    {
        using var dir = new TempSource();
        string args = string.Join(",", Enumerable.Repeat("0x10ffff", 1400));
        var module = Compile(dir.Write("early", $$"""
            export function main() {
                try { String.fromCodePoint(0x110000, {{args}}); }
                catch (error: any) { return error.name; }
                return "did not throw";
            }
            """));
        var vm = new Interpreter(new VMRuntimeLimits { MaximumMemoryBytes = 3000 });
        using var context = vm.CreateContext();
        Assert.Equal("RangeError", Assert.IsType<TsStringValue>(vm.Execute(module, "main", context: context)).Value);
        Assert.Equal(0, context.PendingNativeStringBytes);
    }

    [Fact]
    public void NestedFactoryLedgerUnwindsAfterScriptThrowAndUnderTightLimit()
    {
        using var dir = new TempSource();
        var module = Compile(dir.Write("reenter", """
            class Inner {
                valueOf(): number { throw "chosen"; }
            }
            class Outer {
                valueOf(): number { return String.fromCharCode(65, new Inner() as any).length; }
            }
            export function main() {
                let error: any;
                try { String.fromCodePoint(65, new Outer() as any); } catch (e: any) { error = e; }
                return [error, String.fromCodePoint(66)];
            }
            export function healthy() { return String.fromCharCode(90); }
            """));
        var vm = new Interpreter(new VMRuntimeLimits { MaximumMemoryBytes = 4000 });
        using var context = vm.CreateContext();
        Assert.Equal("[\"chosen\",\"B\"]", Show(vm.Execute(module, "main", context: context)));
        Assert.Equal(0, context.PendingNativeStringBytes);
        Assert.Equal("Z", Assert.IsType<TsStringValue>(vm.Execute(module, "healthy", context: context)).Value);
        Assert.Equal(0, context.PendingNativeStringBytes);
    }

    private static BytecodeModule Compile(string path)
    {
        var compilation = new TypeScriptCompilation(Path.GetDirectoryName(path)!);
        compilation.AddSourceFile(path);
        var compiled = compilation.Compile();
        Assert.False(compilation.Diagnostics.HasErrors,
            string.Join(Environment.NewLine, compilation.Diagnostics.All.Select(x => x.Message)));
        return Assert.Single(compiled.Values).Bytecode;
    }

    private static BytecodeModule Reload(BytecodeModule module)
    {
        using var cache = new MemoryStream();
        BytecodeSerializer.Serialize(cache, module);
        cache.Position = 0;
        return BytecodeSerializer.Deserialize(cache);
    }

    private static string Show(TsValue? value) => value switch
    {
        TsArrayValue a => "[" + string.Join(",", Enumerable.Range(0, a.Value.Count).Select(i => Show(a.Value.Get(i)))) + "]",
        TsStringValue s => JsonSerializer.Serialize(s.Value),
        TsBoolValue b => b.Value ? "true" : "false",
        TsVoid => "undefined",
        TsNull => "null",
        _ => value?.ToString() ?? "<null CLR>"
    };

    private sealed class TempSource : IDisposable
    {
        private readonly string _dir =
            Directory.CreateTempSubdirectory("tsnet-native-string-factories-").FullName;

        internal string Write(string name, string source)
        {
            var path = Path.Combine(_dir, name + ".ts");
            File.WriteAllText(path, source);
            return path;
        }

        public void Dispose() => Directory.Delete(_dir, recursive: true);
    }
}
