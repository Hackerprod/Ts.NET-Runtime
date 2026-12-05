using System.Numerics;
using System.Text;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-114: what no host can build is a script RangeError, with or without a quota. Nothing here builds
// anything large: the length checks are asked directly and the script cases are refused before allocating.
public sealed class EngineCeilingTests
{
    private const long MaxString = 0x3FFFFFDF;

    [Fact]
    public void StringLengthIsCheckedInLongArithmetic()
    {
        Assert.Equal((int)MaxString, EngineCeilings.StringLength(MaxString));
        foreach (long length in new[] { MaxString + 1, int.MaxValue + 1L, long.MaxValue })
            Assert.Equal("RangeError: Invalid string length", Refusal(() => EngineCeilings.StringLength(length)));
        Assert.Equal("ab", EngineCeilings.Concat("a", "b"));
        Assert.Equal("ab", EngineCeilings.Append(new StringBuilder("a"), "b").ToString());
    }

    [Fact]
    public void ArrayLengthsPastTheClrLimitAreRangeErrors()
    {
        Assert.Equal("RangeError: Invalid array length",
            Refusal(() => TsArray.PlanCapacity(Array.MaxLength, Array.MaxLength + 1L, 8, 0, long.MaxValue)));
        Assert.Equal("RangeError: Invalid array length", Refusal(() => TsArray.CheckRangeLength(Array.MaxLength + 1L)));
    }

    [Fact]
    public void BigIntShiftsFollowTheDirectionAndSignOfTheCount()
    {
        var huge = new BigInteger(100_000_000_000);
        Assert.Equal(BigInteger.Zero, EngineCeilings.Shift(0, huge, left: true));
        Assert.Equal(BigInteger.Zero, EngineCeilings.Shift(1, huge, left: false));
        Assert.Equal(BigInteger.MinusOne, EngineCeilings.Shift(-1, huge, left: false));
        Assert.Equal(BigInteger.Zero, EngineCeilings.Shift(1, -huge, left: true));
        Assert.Equal(new BigInteger(20), EngineCeilings.Shift(5, 2, left: true));
        Assert.Equal(new BigInteger(20), EngineCeilings.Shift(5, -2, left: false));
        Assert.Equal(new BigInteger(-2), EngineCeilings.Shift(-5, 2, left: false));
        Assert.Equal("RangeError: Maximum BigInt size exceeded", Refusal(() => EngineCeilings.Shift(1, huge, left: true)));
        Assert.Equal("RangeError: Maximum BigInt size exceeded", Refusal(() => EngineCeilings.Shift(-1, -huge, left: false)));
    }

    [Theory]
    [InlineData("'x'.repeat(1100000000)", "RangeError: Invalid string length")]
    [InlineData("''.padStart(2147483647)", "RangeError: Invalid string length")]
    [InlineData("'ab'.padEnd(1100000000, 'c')", "RangeError: Invalid string length")]
    [InlineData("BigInt.asUintN(2147483000, -1n)", "RangeError: Maximum BigInt size exceeded")]
    [InlineData("1n << 100000000000n", "RangeError: Maximum BigInt size exceeded")]
    [InlineData("1n >> -100000000000n", "RangeError: Maximum BigInt size exceeded")]
    [InlineData("0n << 100000000000n", "0")]
    [InlineData("1n >> 100000000000n", "0")]
    [InlineData("-1n >> 100000000000n", "-1")]
    public async Task AScriptCatchesWhatCannotBeBuilt(string expression, string expected) =>
        Assert.Equal(expected, await Rt08Harness.Run<string>($$"""
            export function main(): string {
                try { return "" + ({{expression}}); } catch (e: any) { return e.name + ": " + e.message; }
            }
            """, builder => builder.ConfigureLimits(limits => limits.MaximumMemoryBytes = long.MaxValue)));

    private static string Refusal(Action action)
    {
        var error = ((TsObjectValue)Assert.Throws<TsThrownException>(action).Value).Value;
        return error.GetField("name") + ": " + error.GetField("message");
    }
}
