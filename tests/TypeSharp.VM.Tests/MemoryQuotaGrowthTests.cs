using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.VM.Tests;

// RT-85: growth near the quota.
public sealed partial class MemoryQuotaMaterializationTests
{
    // 8,192 slots take 65,600 of 100,000 bytes: the double does not fit and an eighth more does.
    [Theory]
    [InlineData("a.push(1)")]
    [InlineData("a.splice(0,0,1)")]
    [InlineData("a.splice(8192,0,1)")]
    [InlineData("a.unshift(1)")]
    [InlineData("a[8192]=1")]
    public void EveryWayOfGrowingByOneTakesAnEighthNearTheQuota(string statement)
    {
        var (result, context) = Run($"function main():any {{ const a:any[]=[]; for(let i=0;i<8192;i++) a.push(i); {statement}; return a; }}");
        Assert.Equal(8193, Array(result).Count);
        Assert.Equal(9216, Array(result).Capacity);
        // splice also returns an empty array of 96 bytes.
        Assert.InRange(context.Heap.LogicalBytes, 64 + 8 * 9216, 64 + 9 * 9216 + 96);
    }

    // `[...a, x]` used to buy 8n slots bytes for the spread and 16n for the element after it.
    [Theory]
    [InlineData("[...a]", 1000, 1000, 64 + 8 * 1000)]
    [InlineData("[...a,7]", 1001, 1125, 64 + 8 * 1125)]
    [InlineData("[...a,7,8,9]", 1003, 1125, 64 + 8 * 1125)]
    [InlineData("[...a,...a,7]", 2001, 2250, 64 + 8 * 2250)]
    [InlineData("[7,...a]", 1001, 1001, 64 + 8 * 1001)]
    [InlineData("[7,...a,8]", 1002, 1126, 64 + 8 * 1126)]
    public void AnElementAfterASpreadDoesNotDoubleTheLiteral(string literal, int count, int capacity, long charged)
    {
        var (result, context) = Run($"function main(a:any[]):any {{ return {literal}; }}", Numbers(1000));
        var array = Array(result);
        Assert.Equal(count, array.Count);
        Assert.Equal(capacity, array.Capacity);
        Assert.Equal(charged, context.Heap.LogicalBytes);
        for (int i = 0; i < count; i++) Assert.False(array.IsHole(i));
    }

    [Fact]
    public void ASmallSpreadWithAnElementAfterItTakesFourSlotsAndThenDoublesAgain()
    {
        var (result, context) = Run("function main(a:any[]):any { const r=[...a,8]; return r; }", Numbers(8));
        Assert.Equal(12, Array(result).Capacity);
        Assert.Equal(64 + 8 * 12, context.Heap.LogicalBytes);
        var (pushed, _) = Run("function main(a:any[]):any { const r=[...a]; for(let i=0;i<5;i++) r.push(i); return r; }", Numbers(8));
        Assert.Equal(24, Array(pushed).Capacity);
        var (empty, emptyContext) = Run("function main(a:any[]):any { return [...a,1]; }", Numbers(0));
        Assert.Equal(1, Array(empty).Capacity);
        Assert.Equal(64 + 8, emptyContext.Heap.LogicalBytes);
    }

    // 190 rounds charge about 175 KB, and about 300 KB when every element after the spread doubled.
    [Theory]
    [InlineData("r=[...r,i]")]
    [InlineData("r=src.reduce((acc:number[],x:number):number[]=>[...acc,x],[] as number[])")]
    public void AccumulatingWithSpreadKeepsItsResult(string accumulate)
    {
        string body = accumulate.Contains("reduce", StringComparison.Ordinal)
            ? $"const src:number[]=[]; for(let i=0;i<190;i++) src.push(i); let r:number[]=[]; {accumulate};"
            : $"let r:number[]=[]; for(let i=0;i<190;i++) {accumulate};";
        var (result, _) = RunWith(200_000, $"function main():any {{ {body} return r.length+':'+r[0]+':'+r[189]; }}");
        Assert.Equal("190:0:189", result?.ToString());
    }

    [Theory]
    [InlineData("a.splice(0,0,1)")]
    [InlineData("a.push(1)")]
    public void GrowthStillStopsWhenAnEighthDoesNotFit(string statement) =>
        Refused($"function main():any {{ const a:any[]=[]; for(let i=0;i<11664;i++) a.push(i); {statement}; return a.length; }}");

    private static (TsValue? Result, TypeSharp.VM.Interpreter.ExecutionContext Context) RunWith(long memory, string source)
    {
        var vm = NewVm(memory);
        var context = vm.CreateContext();
        return (vm.Execute(Compile(source), "main", null, context), context);
    }
}
