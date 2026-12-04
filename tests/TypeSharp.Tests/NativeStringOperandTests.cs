using System.Security.Cryptography;
using System.Text.Json;
using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class NativeStringOperandTests
{
    // These source bytes also run unchanged in Node TypeScript. The instance
    // route controls also cover the inferred primitive computed/spread repair;
    // the exotic legacy pair control intentionally retains VM semantics.
    [Theory]
    [InlineData("alias-routes.ts", "bfccd005a6ef41c6890838a40e5e2b8f8ed09fa31fb35ed8ccb4666a6b151e35", "[\"x\",\"x\",\"x\",\"x\",\"x\",\"x\",\"shadow\",\"function\",true,\"SSSSSS\"]")]
    [InlineData("coercion-boundaries.ts", "b7573c0ec03bf168c12c00798c914ee756b590218641e9fc14db22068d1319b8", "[\"x\",1,55357,128512,55357,\"SNNNP\"]")]
    [InlineData("conditional-exact.ts", "c2774fa59d2c53f3b7526a44728b6cef61eda9ec483d147200fd67b85450b8d2", "[[\"ZA\",\"N\"],[\"ZA\",\"N\"],[\"A\",\"NS\"],[\"A\",\"NS\"],[\"ZA\",\"SS\"],[\"ZA\",\"SS\"],[[\"Z\"],\"NS\"]]")]
    [InlineData("conditional-inherited.ts", "d9100eecf656385b455a3de4a786f45a4f482bea3d276f3168a91897a6096b85", "[[\"ZA\",\"N\"],[\"ZA\",\"N\"],[\"A\",\"NS\"],[\"A\",\"NS\"],[\"ZA\",\"SS\"],[\"ZA\",\"SS\"],[[\"Z\"],\"NS\"]]")]
    [InlineData("conditional-override.ts", "0c90ae569e40cfb0447f29987e0e94a7ae8ad6f82dba9fbab2b0fe8f9dc9d645", "[[\"ZA\",\"V\"],[\"ZA\",\"V\"],[\"AA\",\"VS\"],[\"AA\",\"VS\"],[\"ZA\",\"SS\"],[\"ZA\",\"SS\"],[[\"Z\",\"\"],\"VS\"]]")]
    [InlineData("conditional-own.ts", "4173c0f324a23d31502eb1833ef137e57dc300fd31e2004ab903a483cf778301", "[[\"ZA\",\"n\"],[\"ZA\",\"n\"],[\"A\",\"nt\"],[\"A\",\"nt\"],[\"ZA\",\"tt\"],[\"ZA\",\"tt\"],[[\"Z\"],\"nt\"]]")]
    [InlineData("factory-hints-exact.ts", "596cc238351b144ceebdc89706a7e5dcaa540879645a3a204f11b86043da4609", "[[1,\"NN\"],[1,\"NN\"],[1,\"N\"],[1,\"N\"]]")]
    [InlineData("factory-hints-inherited.ts", "591b0da5bc6fc524ad43d80af4abddc49df2d31adbd24241d432328c528df950", "[[1,\"NN\"],[1,\"NN\"],[1,\"N\"],[1,\"N\"]]")]
    [InlineData("factory-hints-override.ts", "c3e262b81fadcf0cc7fc14f02bea6dbfa94743d7fa6de84ee40ec03e721c8a95", "[[2,\"VV\"],[2,\"VV\"],[2,\"V\"],[2,\"V\"]]")]
    [InlineData("factory-hints-own.ts", "9e1f255878e583b2f379590f33d1437e74d2fe5a937c76f01d8cedab24971a48", "[[1,\"nn\"],[1,\"nn\"],[1,\"n\"],[1,\"n\"]]")]
    [InlineData("instance-routes.ts", "85926584dbed807350542702302d1f6fcaffff698deb4a51f0283f2bc7c41a4b", "[65,65,65,65,65,777,65,777,\"ONONOO\"]")]
    [InlineData("live-relookup.ts", "78a933cc919aa849e5c033af21cc6b14ef68a7f08b16f543b2e93569d0ab958e", "[\"A\",\"A\",true,\"A\",\"OTMNVF\"]")]
    [InlineData("lookups-exact.ts", "2ba4798f4786d5ebd8ab04b43421c96c8036981ca668dfce2cf6be72b590062a", "[[\"A\",\"S\"],[1,\"N\"],[65,\"N\"],[65,\"N\"],[\"A\",\"N\"],[\"A\",\"N\"],[\"A\",\"N\"],[\"ZA\",\"N\"],[\"ZAA\",\"S\"]]")]
    [InlineData("lookups-inherited.ts", "36fe6cdddca9fb610128ff1c768661a4ee4c97dc4ba00f25dbc5cc34e1e59379", "[[\"A\",\"S\"],[1,\"N\"],[65,\"N\"],[65,\"N\"],[\"A\",\"N\"],[\"A\",\"N\"],[\"A\",\"N\"],[\"ZA\",\"N\"],[\"ZAA\",\"S\"]]")]
    [InlineData("lookups-override.ts", "a9d2a7ee19e611cea6b278ee6cc5bf3c34038e52c8575b2313d6467bf0179693", "[[\"A\",\"S\"],[0,\"V\"],[NaN,\"V\"],[undefined,\"V\"],[undefined,\"V\"],[\"\",\"V\"],[\"\",\"V\"],[\"ZAZA\",\"V\"],[\"ZAA\",\"S\"]]")]
    [InlineData("lookups-own.ts", "273d176561b369a5fa2f25bd1c3099a0a3918c87060fe0db0566e764129cbb74", "[[\"A\",\"t\"],[1,\"n\"],[65,\"n\"],[65,\"n\"],[\"A\",\"n\"],[\"A\",\"n\"],[\"A\",\"n\"],[\"ZA\",\"n\"],[\"ZAA\",\"t\"]]")]
    [InlineData("order-own.ts", "ad81522d790c6ee3e28961dc62d43a10bfa09aa45d76a19c80ac4468fde32584", "[true,\"abAB\",0,\"cdDC\",\"ZA\",\"efEF\",\"ZA\",\"ghG\",\"I\",\"ijI\",\"AB\",\"klKL\",\"RangeError\",\"mnoMN\"]")]
    [InlineData("own-fallback.ts", "94814b719a4ee970aa2d5d20db985ec87fa3ca9388ac8cc19be1f6016c3d1ba2", "[\"A\",\"1\",\"OO\",\"TypeError\",\"vs\",\"TypeError\",\"sv\",true,\"B\",\"[object Object]\",\"A\",\"D\",\"[object Object]\",\"A\",\"A\",\"SS\"]")]
    [InlineData("search-exact.ts", "7791fcdcca61e4bf930d94c34fc47fc0916fc6c2c1d798c196273355e9b84803", "[[true,\"SN\"],[true,\"SN\"],[false,\"SN\"],[1,\"SN\"],[1,\"SN\"]]")]
    [InlineData("search-inherited.ts", "e1019ca9276c22158fe251e69b4ed615218bfc7f795cebaeab2853899d321c6d", "[[true,\"SN\"],[true,\"SN\"],[false,\"SN\"],[1,\"SN\"],[1,\"SN\"]]")]
    [InlineData("search-override.ts", "033d411358f47d6ab0f4449f7cf720fd30db880fc3c7782ad1b0c667bf82ad0a", "[[false,\"SV\"],[false,\"SV\"],[true,\"SV\"],[-1,\"SV\"],[1,\"SV\"]]")]
    [InlineData("search-own.ts", "80e7fba871d14c62bcedde93d696d693ddbc2780e1556311d3ffcaa83f6c84ad", "[[true,\"tn\"],[true,\"tn\"],[false,\"tn\"],[1,\"tn\"],[1,\"tn\"]]")]
    [InlineData("pair-delete.ts", "7a5cefa35c70e498359d1f1342145f8c1591d77334d443434e7fa29e7e946ac8", "[\"Z[object Object]\",[\"ZA\",\"B\"],\"NL\"]")]
    [InlineData("receiver-expression.ts", "56c9fbdd2c866d11c1e4310ea8cf3be41eae1cac85dd81aa1cbf0e34c4b85fdd", "[\"B\",\"\",\"Y\",\"Z\",\"Y\",2]")]
    [InlineData("legacy-paired.ts", "e1f19f45159900ba2312d5287f783fc5a771c35cca62a1d8b458851a39c18226", "[\"A\",[\"A[object Object]A\"],\"ZX\",\"R\"]")]
    [InlineData("legacy-actual-template.ts", "02fc7bb6504dc979f5219f34cadb8f61da93f11a89efb2725ac5c9470814d67b", """["A$\u0026!B","ATypeSharp.VM.Memory.TsObject!B",["A","B"],["A","B"]]""")]
    [InlineData("explicit-nan.ts", "26527704a252664e7e5c71d125aeac45c9c0a5ea3999e36e48830efaa87b0dae", "[true,true,true]")]
    public async Task SameSourceThroughOfficialHosting(string name, string sha256, string expected)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "NativeStringOperands", name);
        Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant());
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
    }

    [Fact]
    public async Task IndependentCompiledTargetsAndLegacyImagesSurviveLinkAndCache()
    {
        using var dir = new Sources();
        var left = dir.Write("left", """
            class Parent { label: string = "L"; toString(): string { return this.label; } valueOf(): number { return 1; } }
            class Child extends Parent { toString(): string { return "C" + this.label; } }
            function local() { return "left"; }
            export function leftMain() {
                const suffix = "l";
                const detached = local;
                const object: any = {toString:()=>detached()+suffix};
                const child: any = new Child(); child.label = "L";
                const S: any = String;
                return [S(object), S(child), "ZA".charAt(child)];
            }
            """);
        var right = dir.Write("right", """
            class Parent { label: string = "R"; toString(): string { return this.label; } valueOf(): number { return 0; } }
            class Child extends Parent { valueOf(): number { return 1; } }
            function local() { return "right"; }
            export function rightMain() {
                const suffix = "r";
                const object: any = {toString:()=>local()+suffix};
                const child: any = new Child(); child.label = "R";
                const S: any = String;
                return [S(object), S(child), "ZA".charAt(child)];
            }
            """);
        var length = dir.Write("length", """
            class Count { get length(): number { return 2; } }
            class Derived extends Count {}
            export function oldLength() { return new Uint8Array(new Derived()).length; }
            """);
        var legacy = dir.Write("old", """
            function oldHook() { return 9; }
            export function oldPlain(): any { return { valueOf: oldHook }; }
            export function oldPrimitive() { return "AB".charAt(1); }
            """);
        // RT-97: a derived class adds the class lineage envelope (v20).
        var one = Gc01Wire.Reload(Compile(left), 20, 17, 9);
        var two = Gc01Wire.Reload(Compile(right), 20, 17, 9);
        Gc01Wire.AssertPlus(one, 1);
        Gc01Wire.AssertPlus(two, 1);
        var stockLeft = Gc01Wire.ReadStock("left", File.ReadAllBytes(left), 9);
        var stockRight = Gc01Wire.ReadStock("right", File.ReadAllBytes(right), 9);
        var stockLinked = Gc01Wire.ReadStock("linked", null, 9);
        var standalone = new Interpreter();
        Assert.Equal("""["leftl","CL","A"]""", Show(standalone.Execute(stockLeft, "leftMain")));
        Assert.Equal("""["rightr","R","A"]""", Show(standalone.Execute(stockRight, "rightMain")));
        Assert.Equal("""["leftl","CL","A"]""", Show(standalone.Execute(one, "leftMain")));
        Assert.Equal("""["rightr","R","A"]""", Show(standalone.Execute(two, "rightMain")));
        foreach (var image in new[] { one, two, stockLeft, stockRight })
        {
            var tables = Assert.IsType<Uint8SlotOrigins>(image.Uint8SlotOrigins).Tables;
            Assert.NotEmpty(tables.Sites);
            Assert.All(tables.Groups, group => Assert.Empty(group.LinkPrefix));
        }
        var beforeLength = Reload(Compile(length), 20); // RT-87: Derived inherits an accessor, so a lineage table
        var oldLiteral = Compile(legacy);
        // Construct the standard v2 unmarked representation of the same
        // allocation. The only replaced constant is the operand of NEW_OBJECT.
        var old = Reload(new BytecodeModule(oldLiteral.Name, oldLiteral.Functions.Select(fn =>
            new BytecodeFunction(fn.Name, fn.Instructions, fn.ParameterCount, fn.LocalCount, fn.IsAsync,
                fn.StringConstants.Select(s => s == BytecodeModule.StringObjectLiteralOperand ? "Object" : s).ToArray(),
                fn.IntegerConstants, fn.DoubleConstants, fn.DecimalConstants)).ToArray()), 2);
        var generation = new RuntimeGeneration(1337, new Dictionary<string, TsModule>
        {
            ["left"] = new("left", left, one, 1337), ["right"] = new("right", right, two, 1337),
            ["length"] = new("length", length, beforeLength, 1337), ["old"] = new("old", legacy, old, 1337)
        });
        var none = new HashSet<string>();
        var linked = TypeSharpRuntime.CreateLinkedModule(generation, none, none);
        var relinked = TypeSharpRuntime.CreateLinkedModule(generation, none, none);
        Assert.NotSame(linked, relinked);
        Assert.Equal(2, linked.Functions.Count(fn => fn.Name.EndsWith("_local", StringComparison.Ordinal)));
        BytecodeModule LinkPair(BytecodeModule first, BytecodeModule second) =>
            TypeSharpRuntime.CreateLinkedModule(new RuntimeGeneration(1337,
                new Dictionary<string, TsModule>
                {
                    ["left"] = new("left", left, first, 1337), ["right"] = new("right", right, second, 1337),
                    ["length"] = new("length", length, beforeLength, 1337), ["old"] = new("old", legacy, old, 1337)
                }), none, none);
        // RT-87: the linked images carry the lineage row of `Derived`, which inherits an accessor (v20).
        var originalPair = Gc01Wire.Reload(LinkPair(stockLeft, stockRight), 20, 9);
        var mixed = Gc01Wire.Reload(LinkPair(one, stockRight), 20, 17, 9);
        Gc01Wire.AssertPlus(originalPair, 0);
        Gc01Wire.AssertPlus(mixed, 1);
        Gc01Wire.AssertPlus(linked, 2);
        foreach (var image in new[]
        {
            linked, Gc01Wire.Reload(relinked, 20, 17, 9), Gc01Wire.Reload(linked, 20, 17, 9),
            stockLinked, originalPair, mixed
        })
        {
            var tables = Assert.IsType<Uint8SlotOrigins>(image.Uint8SlotOrigins).Tables;
            Assert.Contains(tables.Groups, group => group.LinkPrefix == "left");
            Assert.Contains(tables.Groups, group => group.LinkPrefix == "right");
            Assert.All(tables.Sites, site =>
            {
                var function = image.Functions[site.Function];
                Assert.Equal(Opcodes.NewObject, function.Instructions[site.Offset]);
            });
            var vm = new Interpreter();
            using var context = vm.CreateContext();
            Assert.Equal("""["leftl","CL","A"]""", Show(vm.Execute(image, "leftMain", context: context)));
            Assert.Equal("""["rightr","R","A"]""", Show(vm.Execute(image, "rightMain", context: context)));
            Assert.Equal("\"B\"", Show(vm.Execute(image, "oldPrimitive", context: context)));
            Assert.Equal("2", Show(vm.Execute(image, "oldLength", context: context)));
            var unmarked = Assert.IsType<TsObjectValue>(vm.Execute(image, "oldPlain", context: context));
            Assert.Equal("Object", unmarked.Value.TypeName);
            Assert.Null(unmarked.Value.StringLiteralImage);
        }

        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(left).AddSourceFile(right)
            .AddSourceFile(length).BuildAsync();
        Assert.Equal("""["leftl","CL","A"]""", Show(runtime.Invoke("leftMain")));
        Assert.Equal("""["rightr","R","A"]""", Show(runtime.Invoke("rightMain")));
        Assert.Equal("2", Show(runtime.Invoke("oldLength")));
    }

    [Fact]
    public void ExactNominalProofRemainsUsableWithoutV9Tables()
    {
        using var dir = new Sources();
        var from = Compile(dir.Write("exact", """
            class Exact { valueOf(): number { return 1; } toString(): string { return "A"; } }
            export function main() { const x: any = new Exact(); return ["ZA".charAt(x), String(x)]; }
            """));
        Assert.NotEmpty(from.MathHookSites);
        var old = Reload(new BytecodeModule(from.Name, from.Functions, from.MathHookSites,
            from.NumberCallSites, from.StringCallSites), 7);
        Assert.Null(old.Uint8SlotOrigins);
        Assert.Equal("""["A","A"]""", Show(new Interpreter().Execute(old, "main")));
    }

    private static BytecodeModule Compile(string path)
    {
        var compilation = new TypeScriptCompilation(Path.GetDirectoryName(path)!);
        compilation.AddSourceFile(path);
        var result = compilation.Compile();
        Assert.False(compilation.Diagnostics.HasErrors,
            string.Join(Environment.NewLine, compilation.Diagnostics.All.Select(x => x.Message)));
        return Assert.Single(result.Values).Bytecode;
    }

    private static BytecodeModule Reload(BytecodeModule module, int version)
    {
        using var bytes = new MemoryStream();
        BytecodeSerializer.Serialize(bytes, module);
        bytes.Position = 4; // existing TSBC wire version
        using var reader = new BinaryReader(bytes, System.Text.Encoding.UTF8, leaveOpen: true);
        Assert.Equal(version, reader.ReadInt32());
        bytes.Position = 0;
        return BytecodeSerializer.Deserialize(bytes);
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

    private sealed class Sources : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("tsnet-native-string-operands-").FullName;
        internal string Write(string name, string source)
        {
            string file = Path.Combine(_dir, name + ".ts");
            File.WriteAllText(file, source);
            return file;
        }
        public void Dispose() => Directory.Delete(_dir, recursive: true);
    }
}
