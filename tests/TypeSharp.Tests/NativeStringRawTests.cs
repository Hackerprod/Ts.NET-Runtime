using System.Security.Cryptography;
using System.Text.Json;
using TypeSharp.Hosting;
using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Parser = TypeSharp.Syntax.Parser.Parser;
using Context = TypeSharp.VM.Interpreter.ExecutionContext;

namespace TypeSharp.Tests;

public sealed class NativeStringRawTests
{
    [Theory]
    [InlineData("args.ts", "21f3278075ebccef8687f528eeecda5c03ede1ede7d8f4e58f6c036170befae1", "[\"abc\",\"aundefinedbc\",\"anullb\",\"XYundefined\",\"\"]")]
    [InlineData("array-hole.ts", "3080b472d930174c1e933fbe41921202f190536270a5aaea98fa6ea08ad1a892", "\"a1undefined2c\"")]
    [InlineData("array-length.ts", "fab937cc77171d929e048793c2f0e3f66df8ed341aab1055a37fdcc3340b7c52", "[\"AXB\",\"L\"]")]
    [InlineData("array-values.ts", "464666805621a74e6944c155cc8c4b124324eb90512f04c42ed901152ee79936", "[\"L,,,M,R\",\"LMR\"]")]
    [InlineData("boxing.ts", "3605ab1c7c049ac0f0ffbd1073ec3e770d087c727395ef78bca0e6cfcb13e699", "[3,55357,90,56832]")]
    [InlineData("bytes-as-length.ts", "1f4d70c3d6b55a1223c9da3d3157a11fb8e859e7c80427181c918a7724a25f3e", "\"AXB\"")]
    [InlineData("bytes.ts", "d2347453236e1d2e830c6692003e632e411d0afaea2510836007069b2f1efbcf", "[\"4X9\",\"\",\"L4,9R\"]")]
    [InlineData("capture-order.ts", "21309aaee172d21ec0fb6c8ccf6b835a91f87fa35896c60f55d2ad78a482b877", "[\"AXZ\",\"RKA\"]")]
    [InlineData("dynamic.ts", "c785e77bcd002dcd7d1415404edcb28da3d0acaa706476c7a2efd785e12e1b85", "\"a1b\"")]
    [InlineData("early-extra.ts", "e6eb72e8da438d6e485833f01f1ce05c440a5ec7f6d7246a4850485d5507699a", "[true,\"E\"]")]
    [InlineData("getter-excluded-type.ts", "4841a44fd814c311f5d2342feb9f0160ede04b09b02c0ab468bb29b5fa1f8d63", "[\"TypeError\",\"\"]")]
    [InlineData("getter-live.ts", "3d44f9bb8a26a834ece22c2c7e7edc2a15c5a2ab63583100114dbbed3e682f4a", "[\"AXZ\",\"G\",\"\"]")]
    [InlineData("getter-positive.ts", "f34e3034eb357a7b6b78cc0e5e8727386316a55aad81a85b4bf0287297d9ec11", "[2,\"G2N\",2,\"8X9\",\"G2NG2N\"]")]
    [InlineData("getter-throw.ts", "15f2a72bc046dacabae93247d37610be28b70e97057f59f7ee4cadba894cb18d", "[\"stop\",\"T\",\"stop\",\"T\"]")]
    [InlineData("limits-shapes.ts", "e6bfe34597131b2e1fca4058674654570c3bc59cd4d670a4b2f374d6d7a101d9", "[true,\"TypeError\",\"TypeError\",\"Y\",\"TVS\",\"\",\"\",\"\",\"\",\"\"]")]
    [InlineData("snapshot.ts", "448b1ac493a18dc2e01c92b808039a4f1c5f7111fffd69934072ba0d5fdd2bb4", "\"AXBYundefined\"")]
    [InlineData("spread.ts", "db873ebe77aa0fc8f9d679f2bfde852a262e1abd7f2e7b6f9c5a7b075e0b882a", "\"a1b2c\"")]
    [InlineData("tag-adjacent.ts", "8c306ec601fa83ea0055dea7f7a43eac3286d2182a3d7f2c06a0b87bf6ce860f", "[\"i\",\"function\",true,\"PXQ\",\"ii\"]")]
    [InlineData("typed-alias.ts", "b6695d7f8fbdccdc36dcb6cf98406c2c77ae2337597595c395706face69b64ef", "\"aXb\"")]
    [InlineData("utf16.ts", "9eeb4a4d8e49916501ac2877c9f7caa9f3ddc79c35de4ecb1bdc26daa7709a22", "[3,55357,90,56832]")]
    public async Task FrozenSourceThroughOfficialHosting(string name, string sha256, string expected)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "NativeStringRaw", name);
        Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant());
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
    }

    private static string Show(TsValue? value) => value switch
    {
        TsArrayValue array => "[" + string.Join(",", Enumerable.Range(0, array.Value.Count)
            .Select(i => Show(array.Value.Get(i)))) + "]",
        TsStringValue text => JsonSerializer.Serialize(text.Value),
        TsBoolValue b => b.Value ? "true" : "false",
        TsVoid => "undefined",
        TsNull => "null",
        _ => value?.ToString() ?? "<null CLR>"
    };

    [Theory]
    [InlineData(4, 4, 1, 8, 5, 8)]
    [InlineData(7, 7, 1, 8, 8, 8)]
    [InlineData(1_000_000_000, 1_000_000_000, 1, NativeString.RawTextCeiling, 1_000_000_001, NativeString.RawTextCeiling)]
    public void CollectorGrowthUsesWidenedArithmetic(int length, int capacity, int append, int ceiling,
        int expectedLength, int expectedCapacity)
    {
        Assert.Equal((expectedLength, expectedCapacity), NativeString.RawTextSize(length, capacity, append, ceiling));
    }

    [Fact]
    public void CollectorSemanticCeilingIsDifferentFromInvalidCountsAndHostBudget()
    {
        TypeError("RangeError", Assert.Throws<TsThrownException>(() => NativeString.RawTextSize(8, 8, 1, 8)));
        TypeError("RangeError", Assert.Throws<TsThrownException>(() =>
            NativeString.RawTextSize(NativeString.RawTextCeiling, NativeString.RawTextCeiling, int.MaxValue)));
        Assert.Throws<ArgumentOutOfRangeException>(() => NativeString.RawTextSize(0, 0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => NativeString.RawTextSize(-1, 0, 0));
    }

    [Theory]
    [InlineData("length", 4000, 100000, "Memory limit")]
    [InlineData("segment", 4000, 100000, "Memory limit")]
    [InlineData("substitution", 4000, 100000, "Memory limit")]
    [InlineData("length", 100000, 1000, "Execution limit")]
    [InlineData("segment", 100000, 1000, "Execution limit")]
    [InlineData("substitution", 100000, 1000, "Execution limit")]
    public void IndependentArrayJoinEntriesBoundWorkAndAllocation(string entry, long bytes, long work, string error)
    {
        var image = Compile("""
            export function length(x: any) { return String.raw({raw:{length:x}}); }
            export function segment(x: any) { return String.raw({raw:[x]}); }
            export function substitution(x: any) { return String.raw({raw:["A","B"]}, x); }
            export function healthy() { return String.raw({raw:["A","B"]},"Z"); }
            """);
        var vm = new Interpreter(new VMRuntimeLimits { MaximumInstructions = work, MaximumMemoryBytes = bytes });
        using var ctx = vm.CreateContext();
        TsValue value = Array(Array(TsValue.FromString(new string('0', 2500))));
        var thrown = Assert.Throws<InvalidOperationException>(() => vm.Execute(image, entry, [value], ctx));
        Assert.StartsWith(error, thrown.Message);
        Clean(ctx);
        ctx.InstructionCount = 0;
        Assert.Equal("AZB", Text(vm.Execute(image, "healthy", context: ctx)));
        Clean(ctx);
    }

    [Fact]
    public void HugeLengthIsLazyEmptyWorkIsChargedAndCancellationUnwinds()
    {
        var image = Compile("""
            export function huge() {
                const mark: any = {id:4};
                const t: any = {raw:{0:{toString:()=>{throw mark;}},length:Infinity}};
                try { String.raw(t); } catch (e: any) { return e === mark; }
                return false;
            }
            export function bounded() { return String.raw({raw:{length:Infinity}}); }
            export function empty(x: any) { return String.raw({raw:x}); }
            export function cancelled(wait: any) {
                const inner: any = {toString:()=>wait()};
                const outer: any = {toString:()=>String.raw({raw:[[inner]]})};
                return String.raw({raw:["left","right"]},outer);
            }
            """);
        var vm = new Interpreter(new VMRuntimeLimits { MaximumInstructions = 1500, MaximumMemoryBytes = 100000 });
        using var ctx = vm.CreateContext();
        Assert.True(Assert.IsType<TsBoolValue>(vm.Execute(image, "huge", context: ctx)).Value);
        Assert.InRange(ctx.InstructionCount, 1, 300);
        Clean(ctx);
        ctx.InstructionCount = 0;
        Assert.StartsWith("Execution limit", Assert.Throws<InvalidOperationException>(
            () => vm.Execute(image, "bounded", context: ctx)).Message);
        Clean(ctx);
        ctx.InstructionCount = 0;
        TsValue empty = Array(Enumerable.Repeat(TsValue.FromString(""), 1000).ToArray());
        Assert.StartsWith("Execution limit", Assert.Throws<InvalidOperationException>(
            () => vm.Execute(image, "empty", [empty], ctx)).Message);
        Clean(ctx);

        var timed = new Interpreter(new VMRuntimeLimits { ExecutionTimeout = TimeSpan.FromSeconds(1) });
        using var timedCtx = timed.CreateContext();
        long observed = 0;
        timed.RegisterHostFunction("wait", (_, _) =>
        {
            observed = timedCtx.PendingNativeStringBytes;
            Assert.True(timedCtx.CancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)));
            // Let the raw-owned conversion itself recheck cancellation.
            return TsValue.FromString("unreachable");
        });
        Assert.ThrowsAny<OperationCanceledException>(
            () => timed.Execute(image, "cancelled", [new TsFunctionValue("wait")], timedCtx));
        Assert.True(observed > 1700, $"Expected nested ledger with traversal scratch; saw {observed}.");
        Clean(timedCtx);
    }

    [Fact]
    public void NestedRawSharesLiveOuterMemoryAndRecoversAfterScriptAndHostStops()
    {
        var image = Compile("""
            export function run(prefix: string, x: any, fail: boolean) {
                const marker: any = {id:4};
                const sub: any = {toString:()=>{
                    if (fail) { throw marker; }
                    return String.raw({raw:[x]});
                }};
                try { return String.raw({raw:[prefix,"R"]},sub); }
                catch (e: any) { if (e === marker) { return "exact"; } throw e; }
            }
            """);
        var vm = new Interpreter(new VMRuntimeLimits { MaximumMemoryBytes = 11000 });
        using var ctx = vm.CreateContext();
        TsValue nested = Array(Array(TsValue.FromString(new string('q', 540))));
        var none = TsValue.FromString("");
        var large = TsValue.FromString(new string('p', 4000));
        Assert.Equal(541, Text(vm.Execute(image, "run", [none,nested,TsValue.FromBool(false)], ctx)).Length);
        Clean(ctx);
        Assert.Equal("exact", Text(vm.Execute(image, "run", [large,nested,TsValue.FromBool(true)], ctx)));
        Clean(ctx);
        var failed = Assert.Throws<InvalidOperationException>(() =>
            vm.Execute(image, "run", [large,nested,TsValue.FromBool(false)], ctx));
        Assert.StartsWith("Memory limit", failed.Message);
        Clean(ctx);
        Assert.Equal(541, Text(vm.Execute(image, "run", [none,nested,TsValue.FromBool(false)], ctx)).Length);
        Clean(ctx);
    }

    [Fact]
    public void ForeignBoxesAndUnrelatedLinkedGenerationDoNotAuthorizeIntrinsicBackingOrGetter()
    {
        var image = Compile("""
            class Source { get length(): number { return 1; } }
            export function source() {
                const x: any = new Source(); x[0] = "A"; return x;
            }
            export function box() { return new String("B"); }
            export function render(x: any) { return String.raw({raw:x}); }
            """);
        var independentImage = Compile("""
            class Source { get length(): number { return 1; } }
            export function source() {
                const x: any = new Source(); x[0] = "J"; return x;
            }
            export function render(x: any) { return String.raw({raw:x}); }
            """);
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        using var foreign = vm.CreateContext();
        var source = Assert.IsType<TsObjectValue>(vm.Execute(image, "source", context: context));
        var box = Assert.IsType<TsObjectValue>(vm.Execute(image, "box", context: context));
        Assert.Equal("B", Render(image, context, box));
        Assert.Equal("", Render(image, foreign, box));
        Assert.Equal("A", Render(image, context, source));
        Assert.Equal("", Render(independentImage, context, source));
        var other = Assert.IsType<TsObjectValue>(vm.Execute(independentImage, "source", context: context));
        Assert.Equal("J", Render(independentImage, context, other));
        Assert.Equal("", Render(image, context, other));

        source.Value.SetField("length", TsValue.Void);
        Assert.Equal("", Render(image, context, source));
        source.Value.SetField("length", TsValue.FromInt32(1));
        Assert.Equal("A", Render(image, context, source));

        string Render(BytecodeModule owner, Context ctx, TsValue x) => Text(vm.Execute(owner, "render", [x], ctx));
    }

    [Fact]
    public void DisplayNamesDoNotConferRawIdentityAndOtherMemberWritesCannotReplaceIt()
    {
        var image = Compile("""
            export function loadRaw() { return String.raw; }
            export function check(root: any, actual: any, replacement: any) {
                const read = root.raw;
                const key: any = "raw";
                root[key] = replacement;
                return [typeof read, read === actual, root[key] === actual];
            }
            export function run(f: any) { return f({raw:["A","B"]}, "X"); }
            """);
        var vm = new Interpreter();
        var actual = Assert.IsType<TsFunctionValue>(vm.Execute(image, "loadRaw"));
        var lookalike = new TsFunctionValue(actual.FunctionName);
        Assert.False(Builtins.TryGet(actual.FunctionName, out _));
        Assert.Equal("[\"function\",true,true]",
            Show(vm.Execute(image, "check", [NativeString.Root, actual, lookalike])));
        Assert.Equal("[\"undefined\",false,false]",
            Show(vm.Execute(image, "check", [new TsFunctionValue("String"), actual, lookalike])));
        Assert.Equal("AXB", Text(vm.Execute(image, "run", [actual])));
        Assert.Throws<InvalidOperationException>(() => vm.Execute(image, "run", [lookalike]));
        vm.RegisterHostFunction(actual.FunctionName, (_, _) => TsValue.FromString("ordinary host"));
        Assert.Equal("ordinary host", Text(vm.Execute(image, "run", [lookalike])));
        Assert.Equal("AXB", Text(vm.Execute(image, "run", [actual])));
    }

    private static TsValue Array(params TsValue[] values)
    {
        var array = new TsArray(values.Length);
        foreach (var value in values) array.Add(value);
        return new TsArrayValue(array);
    }

    private static void Clean(Context ctx)
    {
        Assert.Equal(0, ctx.PendingNativeStringBytes);
        Assert.Empty(ctx.CallStack);
    }

    private static void TypeError(string expected, TsThrownException ex) =>
        Assert.Equal(expected, Text(Assert.IsType<TsObjectValue>(ex.Value).Value.GetField("name")));

    private static string Text(TsValue? value) => Assert.IsType<TsStringValue>(value).Value;

    private static BytecodeModule Compile(string source)
    {
        var parser = new Parser(new Lexer(source).Tokenize());
        var binder = new Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var image = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(image);
        return image;
    }
}
