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

    [Theory]
    [InlineData("a.splice(0,0,1)")]
    [InlineData("a.push(1)")]
    public void GrowthStillStopsWhenAnEighthDoesNotFit(string statement) =>
        Refused($"function main():any {{ const a:any[]=[]; for(let i=0;i<11664;i++) a.push(i); {statement}; return a.length; }}");
}
