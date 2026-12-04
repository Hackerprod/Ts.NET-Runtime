using TypeSharp.IR;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using VmEngine = TypeSharp.VM.Interpreter.Interpreter;
using Context = TypeSharp.VM.Interpreter.ExecutionContext;

namespace TypeSharp.VM.Tests;

// RT-85. Every quota here is small and every length stays at or below 50,000 elements, so a build
// without the checks allocates a few megabytes at most.
public sealed partial class MemoryQuotaMaterializationTests
{
    private const long Quota = 100_000;

    [Theory]
    [InlineData("const a:any[]=[]; for(let i=0;i<50000;i++) a.push(i); return a.length;")]
    [InlineData("const a:any=[]; for(let i=0;i<50000;i++) a.push(i); return a.length;")]
    [InlineData("const a:any[]=[]; for(let i=0;i<50000;i++) a[i]=i; return a.length;")]
    [InlineData("const a:any[]=[]; for(let i=0;i<20000;i++) a.unshift(i); return a.length;")]
    [InlineData("const a:any[]=[]; for(let i=0;i<20000;i++) a.splice(0,0,i); return a.length;")]
    [InlineData("const a:any=[]; for(let i=0;i<20000;i++) a.splice(0,0,i); return a.length;")]
    [InlineData("const a:any[]=[1]; a[50000]=1; return a.length;")]
    [InlineData("const keep:any[]=[]; for(let i=0;i<8;i++){ const a:any[]=[]; a[10000]=i; keep.push(a); } return keep.length;")]
    [InlineData("const keep:any[]=[]; for(let i=0;i<400;i++){ const a:any[]=[]; for(let j=0;j<40;j++) a.push(j); keep.push(a); } return keep.length;")]
    [InlineData("const keep:any[]=[]; for(let i=0;i<60;i++){ const a:any[]=[]; for(let j=0;j<250;j++) a.push(j); delete a[3]; keep.push(a); } return keep.length;")]
    public void ArrayGrowthIsRefusedByTheQuota(string body) =>
        Refused($"function main():any {{ {body} }}");

    [Theory]
    [InlineData("const a:any[]=[]; for(let i=0;i<1000;i++) a.push(i); return a.length + a[999];", 1999)]
    [InlineData("const a:any[]=[1]; a[5000]=2; return a.length + a[5000];", 5003)]
    [InlineData("const a:any[]=[]; for(let i=0;i<300;i++) a.unshift(i); return a[0];", 299)]
    [InlineData("const a:any[]=[1,2]; for(let i=0;i<300;i++) a.splice(1,0,i); return a.length;", 302)]
    public void ArrayGrowthWithinTheQuotaKeepsItsResult(string body, int expected) =>
        Assert.Equal(expected, Number(Run($"function main():any {{ {body} }}").Result));

    [Theory]
    [InlineData(0, 64)]
    [InlineData(1, 64 + 8)]
    [InlineData(5, 64 + 8 * 8)]
    [InlineData(1000, 64 + 8 * 1024)]
    [InlineData(4096, 64 + 8 * 4096)]
    public void APushedArrayIsChargedForItsFinalCapacity(int count, long expected)
    {
        var (result, context) = Run($"function main():any {{ const a:any[]=[]; for(let i=0;i<{count};i++) a.push(7); return a; }}");
        Assert.Equal(count, Array(result).Count);
        Assert.Equal(expected, context.Heap.LogicalBytes);
    }

    [Fact]
    public void ALiteralKeepsItsChargeAndASparseWriteChargesBothBuffers()
    {
        Assert.Equal(64 + 8 * 3, Run("function main():any { return [1,2,3]; }").Context.Heap.LogicalBytes);
        // 8 bytes a slot and one presence byte, both for the 1001 slots the write needs.
        Assert.Equal(64 + 9 * 1001, Run("function main():any { const a:any[]=[]; a[1000]=1; return a; }").Context.Heap.LogicalBytes);
    }

    [Fact]
    public void NearTheQuotaAnArrayGrowsByAnEighthInsteadOfFailingToDouble()
    {
        // 8192 slots are 65,600 bytes; 16384 do not fit in 100,000 but 9216 and later 11664 do.
        var (result, context) = Run("function main():any { const a:any[]=[]; for(let i=0;i<11000;i++) a.push(i); return a; }");
        Assert.Equal(11000, Array(result).Count);
        Assert.Equal(11664, Array(result).Capacity);
        Assert.Equal(64 + 8 * 11664, context.Heap.LogicalBytes);
        Refused("function main():any { const a:any[]=[]; for(let i=0;i<20000;i++) a.push(i); return a.length; }");
    }

    [Fact]
    public void ARefusedSparseWriteAllocatesNothingAndLeavesTheArrayAsItWas()
    {
        var image = Compile("""
            function fits(a:any[]):any { a[100]=1; return a.length; }
            function over(a:any[]):any { a[50000]=1; return a.length; }
            """);
        var vm = NewVm();
        var array = new TsArray();
        array.Add(TsValue.FromInt32(5));
        var argument = new TsArrayValue(array);
        vm.Execute(image, "fits", [argument]);
        Assert.Throws<InvalidOperationException>(() => vm.Execute(image, "over", [argument])); // warm up
        long before = GC.GetAllocatedBytesForCurrentThread();
        Refusal(() => vm.Execute(image, "over", [argument]));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000);
        Assert.Equal(101, array.Count);
        Assert.Equal(101, array.Capacity);
        Assert.True(array.IsHole(50));
        Assert.Equal(1, Number(array.Get(100)));
    }

    [Theory]
    [InlineData("function main():any { const a:any[]=[]; try { for(let i=0;i<50000;i++) a.push(i); } catch(e) { return 'caught'; } return 'done'; }")]
    [InlineData("function main():any { const a:any[]=[]; try { a[50000]=1; } catch(e) { return 'caught'; } finally { a.length; } return 'done'; }")]
    [InlineData("async function one():Promise<number> { return 1; } async function main():Promise<string> { const a:any[]=[]; try { await one(); for(let i=0;i<50000;i++) a.push(await one()); } catch(e) { return 'caught'; } return 'done'; }")]
    [InlineData("function* fill():any { const a:any[]=[]; try { yield 1; for(let i=0;i<50000;i++) a.push(i); yield 2; } catch(e) { yield 3; } } function main():any { try { for(const v of fill()) { } } catch(e) { return 'caught'; } return 'done'; }")]
    [InlineData("function main():any { const a:any[]=[]; const s=[2,1,3]; try { s.sort((x:number,y:number):number=>{ for(let i=0;i<50000;i++) a.push(i); return x-y; }); } catch(e) { return 'caught'; } return 'done'; }")]
    [InlineData("function main():any { const a:any[]=[]; const s:any[]=[2,1,3]; delete s[1]; try { s.sort((x:any,y:any):number=>{ for(let i=0;i<50000;i++) a.push(i); return 0; }); } catch(e) { return 'caught'; } return 'done'; }")]
    [InlineData("function main():any { const a:any[]=[]; const s=[2,1,3]; try { s.toSorted((x:number,y:number):number=>{ for(let i=0;i<50000;i++) a.push(i); return x-y; }); } catch(e) { return 'caught'; } return 'done'; }")]
    public void ScriptCannotCatchTheGrowthRefusal(string source) => Refused(source);

    [Theory]
    [InlineData("function main(a:any[]):any { for(let i=0;i<50000;i++) a.push(i); return a.length; }")]
    [InlineData("function main(a:any[]):any { a[a.length+50000]=1; return a.length; }")]
    [InlineData("function main(a:any):any { for(let i=0;i<50000;i++) a.push(i); return a.length; }")]
    [InlineData("function main(a:any[]):any { for(let i=0;i<20000;i++) a.unshift(i); return a.length; }")]
    [InlineData("function main(a:any[]):any { for(let i=0;i<20000;i++) a.splice(0,0,i); return a.length; }")]
    public void AHostCreatedArrayIsChargedWhenScriptGrowsIt(string source) =>
        Refused(source, new TsArrayValue(new TsArray()));

    [Fact]
    public void AHostCreatedArrayIsChargedOnceForTheBuffersItGrowsInto()
    {
        var array = new TsArray();
        var (_, context) = Run("function main(a:any[]):any { for(let i=0;i<1000;i++) a.push(i); return a.length; }",
            new TsArrayValue(array));
        Assert.Equal(1024, array.Capacity);
        Assert.Equal(8 * 1024, context.Heap.LogicalBytes);
    }

    [Fact]
    public void TheHostMayAppendToAScriptArrayBetweenCalls()
    {
        var image = Compile("function make():any { const a:any[]=[1]; return a; } function size(a:any[]):any { a.push(2); return a.length; }");
        var vm = NewVm();
        var array = Array(vm.Execute(image, "make"));
        for (int i = 0; i < 20_000; i++) array.Add(TsValue.FromInt32(i)); // past the quota, with no call running
        Assert.Equal(20_002, Number(vm.Execute(image, "size", [new TsArrayValue(array)])));
    }

    [Fact]
    public void AHostFunctionAppendingDuringACallIsRefused()
    {
        var image = Compile("function main(fill:any):any { const a:any[]=[1]; fill(a); return a.length; }");
        var vm = NewVm();
        vm.RegisterHostFunction("fill", (_, args) =>
        {
            var array = Array(args[0]);
            for (int i = 0; i < 50_000; i++) array.Add(TsValue.FromInt32(i));
            return TsValue.Void;
        });
        Refusal(() => vm.Execute(image, "main", [new TsFunctionValue("fill")]));
    }

    [Fact]
    public void AllocateArrayRefusesBeforeAllocatingDuringACall()
    {
        var image = Compile("function main(make:any):any { return make(); }");
        var vm = NewVm();
        long allocated = -1;
        vm.RegisterHostFunction("make", (_, _) =>
        {
            Refusal(() => vm.Heap.AllocateArray(20_000)); // warm up
            long before = GC.GetAllocatedBytesForCurrentThread();
            Refusal(() => vm.Heap.AllocateArray(50_000));
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            return TsValue.Void;
        });
        vm.Execute(image, "main", [new TsFunctionValue("make")]);
        Assert.InRange(allocated, 0, 100_000);
    }

    private static VmEngine NewVm(long memory = Quota, long instructions = 5_000_000) =>
        new(new VMRuntimeLimits { MaximumMemoryBytes = memory, MaximumInstructions = instructions });

    private static (TsValue? Result, Context Context) Run(string source, params TsValue[] args)
    {
        var vm = NewVm();
        var context = vm.CreateContext();
        return (vm.Execute(Compile(source), "main", args, context), context);
    }

    private static void Refused(string source, params TsValue[] args)
    {
        var image = Compile(source);
        Refusal(() => NewVm().Execute(image, "main", args));
    }

    private static void Refusal(Action execute) =>
        Assert.StartsWith("Memory limit exceeded", Assert.Throws<InvalidOperationException>(execute).Message);

    private static TsArray Array(TsValue? value) => Assert.IsType<TsArrayValue>(value).Value;

    private static double Number(TsValue? value) => value switch
    {
        TsInt32Value i => i.Value,
        TsInt64Value l => l.Value,
        TsFloat64Value f => f.Value,
        _ => throw new Xunit.Sdk.XunitException($"Expected a number, got {value?.ValueType}: {value}")
    };

    private static BytecodeModule Compile(string source)
    {
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(source).Tokenize());
        var binder = new TypeSharp.Semantics.Binder.Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var image = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(image);
        return image;
    }
}
