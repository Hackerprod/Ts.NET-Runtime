using System.Reflection;
using System.Text.RegularExpressions;
using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Context = TypeSharp.VM.Interpreter.ExecutionContext;
using Parser = TypeSharp.Syntax.Parser.Parser;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

public sealed class StringRegExpTests
{
    [Fact]
    public void RegistryUsesScriptMatcherWithoutChangingHostRegexAndSplitIsDense()
    {
        var comma = new TsRegexValue("(,)|(z)", "gy");
        var marker = TsValue.FromString("do not read");
        SetCursor(comma, marker);

        var parts = Array(Registry("split", "a,b", comma, TsValue.FromFloat64(3.9)));
        Assert.Equal(3, parts.Count);
        Assert.Equal("a", Text(parts.Get(0)));
        Assert.Equal(",", Text(parts.Get(1)));
        Assert.False(parts.IsHole(2));
        Assert.Same(TsValue.Void, parts.Get(2));
        Assert.Equal(4, Array(Registry("split", "a,b", comma, TsValue.FromInt32(-1))).Count);
        Assert.Equal(0, Array(Registry("split", "a,b", comma, TsValue.FromInt64(4294967296))).Count);
        Assert.Same(marker, Cursor(comma));

        var digit = new TsRegexValue(@"\d", "g");
        var script = (Regex)typeof(TsRegexValue).GetProperty("ScriptMatcher", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(digit)!;
        Assert.NotSame(digit.Regex, script);
        Assert.Equal(digit.Regex.MatchTimeout, script.MatchTimeout);
        Assert.Equal(digit.Regex.Options, script.Options);
        Assert.True(digit.Test("٢"));
        SetCursor(digit, TsValue.FromInt32(5));
        Assert.Equal("٢Y", Text(Registry("replace", "٢1", digit, TsValue.FromString("Y"))));
        Assert.Equal(0d, Cursor(digit).RawValue);
        Assert.True(digit.Test("٢"));
        Assert.Same(digit.Regex, digit.RawValue);

        var unsupported = new TsRegexValue("x", "d");
        SetCursor(unsupported, marker);
        Assert.Equal("xax", Text(Registry("replace", "xax", unsupported, TsValue.FromString("Y"))));
        Assert.Same(marker, Cursor(unsupported));
    }

    [Fact]
    public void SplitBackingGrowthChecksTheSignedCapacityBoundWithoutAllocatingIt()
    {
        var native = typeof(Builtins).Assembly.GetType("TypeSharp.VM.Interpreter.NativeString")!;
        var grow = native.GetMethod("GrowRegexVector", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(grow);
        Assert.Equal(8, grow.Invoke(null, [4]));
        var error = Assert.Throws<TargetInvocationException>(() => grow.Invoke(null, [int.MaxValue / 2 + 1]));
        Assert.IsType<OverflowException>(error.InnerException);
    }

    [Fact]
    public void StickyUnicodeOffsetAndSplitBoundariesUseUtf16Units()
    {
        var rx = new TsRegexValue("😀", "uy");
        SetCursor(rx, TsValue.FromFloat64(1.9));
        Assert.Equal("Xa", Text(Registry("replace", "😀a", rx, TsValue.FromString("X"))));
        Assert.Equal(2d, Cursor(rx).RawValue);

        var units = Array(Registry("split", "😀z", new TsRegexValue("(?:)", ""), TsValue.Void));
        Assert.Equal(3, units.Count);
        Assert.Equal('\uD83D', Assert.Single(Text(units.Get(0))));
        Assert.Equal('\uDE00', Assert.Single(Text(units.Get(1))));
        var pair = Array(Registry("split", "😀z", new TsRegexValue("(?:)", "u"), TsValue.Void));
        Assert.Equal(2, pair.Count);
        Assert.Equal("😀", Text(pair.Get(0)));
    }

    [Fact]
    public void SubstitutionsAndNamedGroupsPreserveEmptyCapturesAndTokenBoundaries()
    {
        var labeled = new TsRegexValue("(?<first>x)(?<missing>z)?", "");
        var result = Registry("replace", "axb", labeled,
            TsValue.FromString("[$$][$&][$01][$12][$0][$<first>][$<missing>][$<unknown>]"));
        Assert.Equal("a[$][x][x][x2][$0][x][][]b", Text(result));

        var image = Compile("""
            export function run(): any {
                let held: any = undefined;
                const r: any = /(?<first>x)(?<missing>z)?/;
                const output = "axb".replace(r, (m: string, x: string, z: any, i: number, src: string, g: any) => {
                    held = g;
                    return { toString: () => "[" + x + i + src + "]" };
                });
                return [output, held];
            }
            """);
        var actual = Array(new Vm().Execute(image, "run"));
        Assert.Equal("a[x1axb]b", Text(actual.Get(0)));
        var fields = Assert.IsType<TsObjectValue>(actual.Get(1)).Value.Fields;
        Assert.Equal(2, fields.Count);
        Assert.Equal("x", Text(fields["first"]));
        Assert.Same(TsValue.Void, fields["missing"]);
    }

    [Fact]
    public void CapturedAndNamedCallbacksAreExactAcrossWarmAndDeserializedRuns()
    {
        const string source = """
            function shared(full: string): string { return "<" + full + ">"; }
            function erased(shared: any, s: any, r: any): string { return s.replace(r, shared); }
            export function main(): any {
                let count = 0;
                const r: any = /(x)(z)?/g;
                const held = shared;
                const closure = (m: string, x: string, z: any, i: number, src: string): string => {
                    if (z !== undefined || x !== "x" || src !== "xax") return "invalid";
                    if (count === 0 && r.lastIndex !== 0) return "cursor";
                    ++count;
                    r.lastIndex = 8;
                    return "[" + m + i + "$&]";
                };
                const first = erased(held, "xax", r);
                const second = erased(closure, "xax", r);
                return [first, second, count, r.lastIndex];
            }
            """;
        var image = Compile(source);
        using var bytes = new MemoryStream();
        BytecodeSerializer.Serialize(bytes, image);
        bytes.Position = 0;
        var loaded = BytecodeSerializer.Deserialize(bytes);
        foreach (var form in new[] { image, loaded })
        {
            var vm = new Vm();
            using var context = vm.CreateContext();
            for (int i = 0; i < 2; ++i)
            {
                var result = Array(vm.Execute(form, "main", context: context));
                Assert.Equal("<x>a<x>", Text(result.Get(0)));
                Assert.Equal("[x0$&]a[x2$&]", Text(result.Get(1)));
                Assert.Equal("2", result.Get(2).ToString());
                Assert.Equal("8", result.Get(3).ToString());
                Clean(context);
            }
        }
    }

    [Fact]
    public void OnlySameContextAndImageMayInvokeManagedCallbackAndHostRegistryIsNotCalled()
    {
        const string source = """
            function ordinary(m: string): string { return "[" + m + "]"; }
            async function asynchronous(m: string): any { return m; }
            function* generator(m: string): any { yield m; }
            export function acquire(): any { return ordinary; }
            export function acquireAsync(): any { return asynchronous; }
            export function acquireGenerator(): any { return generator; }
            export function invoke(f: any, r: any): string {
                const s: any = "xax";
                return s.replace(r, f);
            }
            export function direct(f: any): any { return f("x"); }
            """;
        var image = Compile(source);
        var independent = Compile(source);
        var vm = new Vm();
        using var live = vm.CreateContext();
        using var foreign = vm.CreateContext();
        var callback = Assert.IsType<TsFunctionValue>(vm.Execute(image, "acquire", context: live));
        var asynchronous = Assert.IsType<TsFunctionValue>(vm.Execute(image, "acquireAsync", context: live));
        var generator = Assert.IsType<TsFunctionValue>(vm.Execute(image, "acquireGenerator", context: live));
        int nativeCalls = 0;
        const string unique = "gc02.registeredCallbackEvidence";
        vm.RegisterHostFunction(unique, (_, _) => { ++nativeCalls; return TsValue.FromString("host"); });
        var host = new TsFunctionValue(unique); // ordinary reference to real public registration
        var rx = new TsRegexValue("x", "g");
        var marker = TsValue.FromInt32(17);

        Assert.Equal("host", Text(vm.Execute(image, "direct", [host], live)));
        foreach (var excluded in new[] {
            (image, foreign, callback), (independent, live, callback), (image, live, host),
            (image, live, asynchronous), (image, live, generator) })
        {
            SetCursor(rx, marker);
            Assert.Equal("xax", Text(vm.Execute(excluded.Item1, "invoke", [excluded.Item3, rx], excluded.Item2)));
            Assert.Same(marker, Cursor(rx));
            Clean(excluded.Item2);
        }
        foreach (var function in new[] { callback, host })
        {
            Assert.Equal("xax", Text(Registry("replace", "xax", rx, function)));
            Assert.Same(marker, Cursor(rx));
        }
        Assert.Equal(1, nativeCalls);
        Assert.Equal("host", Text(vm.Execute(image, "direct", [host], live)));
        Assert.Equal(2, nativeCalls);

        Assert.Equal("[x]a[x]", Text(vm.Execute(image, "invoke", [callback, rx], live)));
        Assert.Equal(0d, Cursor(rx).RawValue);
        Clean(live);
    }

    [Fact]
    public void BudgetFailuresUnwindOnlyCurrentOperationAndContextCanContinue()
    {
        var image = Compile("""
            export function large(s: any, r: any): any { return s.split(r); }
            export function replace(s: any, r: any): any {
                return s.replace(r, (m: string) => { return "[" + m + "]"; });
            }
            export function continueRun(): string { return "ok"; }
            """);
        var s = TsValue.FromString(new string('x', 100));
        var rx = new TsRegexValue("(x)", "g");
        var limits = new VMRuntimeLimits { MaximumInstructions = 75 };
        var vm = new Vm(limits);
        using var ctx = vm.CreateContext();
        var work = Assert.Throws<InvalidOperationException>(() => vm.Execute(image, "large", [s, rx], ctx));
        Assert.Contains("Execution limit exceeded", work.Message);
        Clean(ctx);
        limits.MaximumInstructions = 10000;
        ctx.InstructionCount = 0;
        limits.MaximumMemoryBytes = 3500;
        var mem = Assert.Throws<InvalidOperationException>(() => vm.Execute(image, "replace", [s, rx], ctx));
        Assert.Contains("Memory limit exceeded", mem.Message);
        Clean(ctx);
        limits.MaximumMemoryBytes = 100000;
        Assert.Equal("ok", Text(vm.Execute(image, "continueRun", context: ctx)));
        Clean(ctx);
    }

    [Fact]
    public void CursorHookCancellationDoesNotCommitAnotherWriteAndClearsPendingReservations()
    {
        var image = Compile("""export function run(s: any, r: any): string { return s.replace(r, "Y"); }""");
        var vm = new Vm();
        using var context = vm.CreateContext();
        var cts = (CancellationTokenSource)typeof(Context).GetField("_cts", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(context)!;
        vm.RegisterHostFunction("gc02.cancelDuringCursorEvidence", (_, _) => { cts.Cancel(); return TsValue.FromInt32(0); });
        var cursor = new TsObject("Object");
        cursor.SetField("valueOf", new TsFunctionValue("gc02.cancelDuringCursorEvidence"));
        var marker = TsValue.FromObject(cursor);
        var regex = new TsRegexValue("x", "y");
        SetCursor(regex, marker);
        Assert.Throws<OperationCanceledException>(() => vm.Execute(image, "run", [TsValue.FromString("x"), regex], context));
        Assert.Same(marker, Cursor(regex));
        Clean(context);
    }

    [Fact]
    public void CallbackCanReenterAndThrowWithoutOverwritingItsCursorOrCallingAgain()
    {
        var image = Compile("""
            export function run(): any {
                const r: any = /x/g;
                let calls = 0;
                let nested = "";
                let failure: any = "";
                try {
                    "xax".replace(r, (m: string) => {
                        ++calls;
                        nested = "b,c".split(/(,)/).join("|");
                        r.lastIndex = 6;
                        throw "stopped";
                    });
                } catch (e) { failure = e; }
                return [calls, nested, r.lastIndex, failure, "x".replace(/x/, "ok")];
            }
            """);
        var vm = new Vm();
        using var context = vm.CreateContext();
        var result = Array(vm.Execute(image, "run", context: context));
        Assert.Equal("1", result.Get(0).ToString());
        Assert.Equal("b|,|c", Text(result.Get(1)));
        Assert.Equal("6", result.Get(2).ToString());
        Assert.Equal("stopped", Text(result.Get(3)));
        Assert.Equal("ok", Text(result.Get(4)));
        Clean(context);
    }

    [Fact]
    public void LiveStringBoxKeepsItsManagedOwnMethodAheadOfTheNativeSurface()
    {
        var image = Compile("""
            export function run(): any {
                const b: any = new String("xax");
                b.replace = () => "own";
                const own = b.replace(/x/g, "Y");
                delete b.replace;
                const native = b.replace(/x/g, "Y");
                const detached: any = b.replace;
                let caught = false;
                try { detached(/x/g, "Y"); } catch (e) { caught = true; }
                return [own, native, caught];
            }
            """);
        var result = Array(new Vm().Execute(image, "run"));
        Assert.Equal("own", Text(result.Get(0)));
        Assert.Equal("YaY", Text(result.Get(1)));
        Assert.True(Assert.IsType<TsBoolValue>(result.Get(2)).Value);
    }

    // Evidence-only inspection of the already executed managed operation.
    private static readonly PropertyInfo CursorProperty =
        typeof(TsRegexValue).GetProperty("ScriptLastIndex", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static TsValue Cursor(TsRegexValue regex) => (TsValue)CursorProperty.GetValue(regex)!;

    private static void SetCursor(TsRegexValue regex, TsValue value) => CursorProperty.SetValue(regex, value);

    private static void Clean(Context ctx)
    {
        Assert.Empty(ctx.CallStack);
        Assert.Equal(0L, typeof(Context).GetProperty("PendingNativeStringBytes", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(ctx));
    }

    private static TsValue Registry(string method, string text, TsRegexValue regex, TsValue last)
    {
        Assert.True(Builtins.TryGet("String::" + method, out var builtin));
        return builtin!([TsValue.FromString(text), regex, last]);
    }

    private static string Text(TsValue? value) => Assert.IsType<TsStringValue>(value).Value;
    private static TsArray Array(TsValue? value) => Assert.IsType<TsArrayValue>(value).Value;

    private static BytecodeModule Compile(string source)
    {
        var parser = new Parser(new Lexer(source).Tokenize());
        var binder = new Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var module = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(module);
        return module;
    }
}
