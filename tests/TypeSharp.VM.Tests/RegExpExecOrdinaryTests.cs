using System.Reflection;
using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Context = TypeSharp.VM.Interpreter.ExecutionContext;
using Parser = TypeSharp.Syntax.Parser.Parser;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

public sealed class RegExpExecOrdinaryTests
{
    [Fact]
    public void PositionalArrayOwnSlotsAndUndefinedCapture()
    {
        var vm = new Vm();
        var image = Compile("""
            export function main(s:string):any {
                let r=/ab(c)?()/;
                let hit:any=r.exec(s); let plain:any=['plain'];
                return [hit,hit.index,hit['index'],hit.input,hit['input'],hit.groups,
                    hit['groups'],hit.length,hit['length'],plain.index,'groups' in hit];
            }
            """);
        var input = TsValue.FromString("zabz");
        var r = Array(Run(vm, image, "main", null, input));
        var hit = Array(r.Get(0));
        var dense = (TsValue[])typeof(TsArray).GetField("_elements", Hidden)!.GetValue(hit)!;
        Assert.Equal(3, dense.Length);
        Assert.Equal(3, hit.Count);
        Assert.All(Enumerable.Range(0, 3), i => Assert.False(hit.IsHole(i)));
        Assert.Equal("ab", Text(dense[0]));
        Assert.Same(TsValue.Void, dense[1]);
        Assert.Equal("", Text(dense[2]));
        Assert.Equal(1d, Number(r.Get(1)));
        Assert.Equal(1d, Number(r.Get(2)));
        Assert.Same(input, r.Get(3));
        Assert.Same(input, r.Get(4));
        Assert.Same(TsValue.Void, r.Get(5));
        Assert.Same(TsValue.Void, r.Get(6));
        Assert.Equal(3d, Number(r.Get(7)));
        Assert.Equal(3d, Number(r.Get(8)));
        Assert.Same(TsValue.Void, r.Get(9));
        Assert.True(Assert.IsType<TsBoolValue>(r.Get(10)).Value);
        Assert.False((bool)typeof(TsArray).GetMethod("IsLiveOrdinaryArray", Hidden)!.Invoke(hit, [vm.Heap])!);
    }

    [Fact]
    public void GlobalStickyAndPlainCursorWritesAreLocal()
    {
        var vm = new Vm();
        var image = Compile("""
            export function plain():any { return /a/; }
            export function global():any { return /a/g; }
            export function sticky():any { return /a/y; }
            export function exec(r:any,s:string):any { return r.exec(s); }
            export function test(r:any,s:string):boolean { return r.test(s); }
            """);
        var plain = Assert.IsType<TsRegexValue>(Run(vm, image, "plain", null));
        var g = Assert.IsType<TsRegexValue>(Run(vm, image, "global", null));
        var y = Assert.IsType<TsRegexValue>(Run(vm, image, "sticky", null));
        var other = Assert.IsType<TsRegexValue>(Run(vm, image, "global", null));
        var saved = TsValue.FromString("1");
        SetCursor(plain, saved);
        SetCursor(g, saved);
        SetCursor(y, saved);
        var otherCursor = Cursor(other);
        var input = TsValue.FromString("baa");
        Assert.Equal("a", Text(Array(Run(vm, image, "exec", null, plain, input)).Get(0)));
        Assert.Same(saved, Cursor(plain));
        Assert.Same(TsValue.Null, Run(vm, image, "exec", null, plain, TsValue.FromString("z")));
        Assert.Same(saved, Cursor(plain));
        foreach (var r in new[] { g, y })
        {
            Assert.True(Assert.IsType<TsBoolValue>(Run(vm, image, "test", null, r, input)).Value);
            Assert.Equal(2d, Number(Cursor(r)));
            Assert.Equal("a", Text(Array(Run(vm, image, "exec", null, r, input)).Get(0)));
            Assert.Equal(3d, Number(Cursor(r)));
            Assert.Same(TsValue.Null, Run(vm, image, "exec", null, r, input));
            Assert.Equal(0L, BitConverter.DoubleToInt64Bits(Number(Cursor(r))));
        }
        Assert.Same(otherCursor, Cursor(other));
    }

    [Fact]
    public void NamedCaptureRemainsOutsideExecWithoutCursorWrite()
    {
        var vm = new Vm();
        var image = Compile("""
            export function make():any { return /(?<letter>a)/g; }
            export function exec(r:any):any {
                try { return r.exec('ba'); } catch(e) { let x:any=e; return x.name; }
            }
            export function test(r:any):boolean { return r.test('ba'); }
            """);
        var regex = Assert.IsType<TsRegexValue>(Run(vm, image, "make", null));
        foreach (var cursor in new[] { TsValue.FromFloat64(1), TsValue.FromFloat64(99) })
        {
            SetCursor(regex, cursor);
            Assert.Equal("TypeError", Text(Run(vm, image, "exec", null, regex)));
            Assert.Same(cursor, Cursor(regex));
        }
        SetCursor(regex, TsValue.FromFloat64(1));
        Assert.True(Assert.IsType<TsBoolValue>(Run(vm, image, "test", null, regex)).Value);
        Assert.Equal(2d, Number(Cursor(regex)));
    }

    [Fact]
    public void InputBoundaryAndDetachedReferenceDoNotEnterMatcher()
    {
        var vm = new Vm();
        var image = Compile("""
            export function make():any { return /a/g; }
            export function exec(r:any,x:any):any {
                try { return r.exec(x); } catch(e) { let err:any=e; return err.name; }
            }
            export function detached(r:any):any {
                let method=r.exec;
                try { return method(r,'a'); } catch(e) { let err:any=e; return err.name; }
            }
            """);
        var regex = Assert.IsType<TsRegexValue>(Run(vm, image, "make", null));
        var marker = TsValue.FromString("0");
        SetCursor(regex, marker);
        Assert.Equal("TypeError", Text(Run(vm, image, "exec", null, regex, TsValue.FromInt32(7))));
        Assert.Equal("TypeError", Text(Run(vm, image, "detached", null, regex)));
        Assert.Same(marker, Cursor(regex));
        var objectCursor = TsValue.FromObject(new TsObject("Object"));
        SetCursor(regex, objectCursor);
        Assert.Equal("TypeError", Text(Run(vm, image, "exec", null, regex, TsValue.FromString("a"))));
        Assert.Same(objectCursor, Cursor(regex));
        Assert.Equal("TypeError", Text(Run(vm, image, "exec", null, regex, TsValue.FromString("b"))));
        Assert.Same(objectCursor, Cursor(regex));
    }

    [Fact]
    public void OrdinaryMatchAccountsRetainedStorageAndClearsPending()
    {
        var vm = new Vm();
        var image = Compile("""
            export function make():any { return /(a)(b)?/; }
            export function named():any { return /(?<letter>a)/; }
            export function exec(r:any,s:any):any { return r.exec(s); }
            export function reject(r:any,s:any):any {
                try { return r.exec(s); } catch(e) { let err:any=e; return err.name; }
            }
            export function control(r:any,s:any):any { return s; }
            """);
        using var context = vm.CreateContext();
        var plain = Assert.IsType<TsRegexValue>(Run(vm, image, "make", context));
        var named = Assert.IsType<TsRegexValue>(Run(vm, image, "named", context));
        var s = TsValue.FromString("za");
        var marker = Cursor(plain);
        long before = context.Heap.LogicalBytes;
        long steps = context.InstructionCount;
        Run(vm, image, "control", context, plain, s);
        long controlSteps = context.InstructionCount - steps;
        Assert.Equal(before, context.Heap.LogicalBytes);
        for (int i = 0; i < 2; i++)
        {
            before = context.Heap.LogicalBytes;
            steps = context.InstructionCount;
            Assert.Equal("a", Text(Array(Run(vm, image, "exec", context, plain, s)).Get(0)));
            Assert.Equal(348L, context.Heap.LogicalBytes - before);
            Assert.True(context.InstructionCount - steps > controlSteps);
            Assert.Equal(0L, Pending(context));
            Assert.Same(marker, Cursor(plain));
        }
        before = context.Heap.LogicalBytes;
        Assert.Same(TsValue.Null, Run(vm, image, "exec", context, plain, TsValue.FromString("z")));
        Assert.Equal("TypeError", Text(Run(vm, image, "reject", context, plain, TsValue.FromInt32(7))));
        var namedCursor = Cursor(named);
        Assert.Equal("TypeError", Text(Run(vm, image, "reject", context, named, s)));
        Assert.Equal(before, context.Heap.LogicalBytes);
        Assert.Equal(0L, Pending(context));
        Assert.Same(marker, Cursor(plain));
        Assert.Same(namedCursor, Cursor(named));
    }

    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly PropertyInfo LastIndex = typeof(TsRegexValue).GetProperty("ScriptLastIndex", Hidden)!;
    private static TsValue Cursor(TsRegexValue value) => (TsValue)LastIndex.GetValue(value)!;
    private static void SetCursor(TsRegexValue value, TsValue cursor) => LastIndex.SetValue(value, cursor);
    private static long Pending(Context context) => (long)typeof(Context).GetProperty("PendingNativeStringBytes", Hidden)!.GetValue(context)!;
    private static TsArray Array(TsValue value) => Assert.IsType<TsArrayValue>(value).Value;
    private static string Text(TsValue value) => Assert.IsType<TsStringValue>(value).Value;
    private static double Number(TsValue value) => Convert.ToDouble(value.RawValue);
    private static TsValue Run(Vm vm, BytecodeModule image, string entry, Context? context, params TsValue[] args) =>
        Assert.IsAssignableFrom<TsValue>(vm.Execute(image, entry, args, context));

    private static BytecodeModule Compile(string source)
    {
        var parser = new Parser(new Lexer(source).Tokenize());
        var binder = new Binder();
        var tree = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var image = BytecodeCompiler.Compile(new IRGenerator().Generate(tree));
        BytecodeVerifier.Verify(image);
        return image;
    }
}
