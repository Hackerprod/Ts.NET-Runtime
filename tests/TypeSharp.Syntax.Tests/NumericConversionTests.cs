using TypeSharp.Syntax;
using Xunit;

namespace TypeSharp.Syntax.Tests;

public class NumericConversionTests
{
    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(double.PositiveInfinity, int.MaxValue)]
    [InlineData(double.NegativeInfinity, int.MinValue)]
    [InlineData(2147483647.0, int.MaxValue)]
    [InlineData(2147483648.0, int.MaxValue)]
    [InlineData(4294967296.5, int.MaxValue)]
    [InlineData(1e300, int.MaxValue)]
    [InlineData(-2147483648.0, int.MinValue)]
    [InlineData(-2147483649.0, int.MinValue)]
    [InlineData(-1e300, int.MinValue)]
    [InlineData(1.9, 1)]
    [InlineData(-1.9, -1)]
    [InlineData(-0.0, 0)]
    public void SaturatingToInt32(double input, int expected)
    {
        Assert.Equal(expected, NumericConversion.SaturatingToInt32(input));
        if (!double.IsFinite(input) || Math.Abs(input) < 1e30)
            Assert.Equal(expected, NumericConversion.SaturatingToInt32((float)input));
    }

    [Theory]
    [InlineData(double.NaN, 0L)]
    [InlineData(double.PositiveInfinity, long.MaxValue)]
    [InlineData(double.NegativeInfinity, long.MinValue)]
    [InlineData(9223372036854775808.0, long.MaxValue)]
    [InlineData(1e300, long.MaxValue)]
    [InlineData(-9223372036854775808.0, long.MinValue)]
    [InlineData(-1e300, long.MinValue)]
    [InlineData(4294967296.5, 4294967296L)]
    [InlineData(-4294967296.5, -4294967296L)]
    public void SaturatingToInt64(double input, long expected) =>
        Assert.Equal(expected, NumericConversion.SaturatingToInt64(input));

    [Theory]
    [InlineData(double.NaN, 0u)]
    [InlineData(double.PositiveInfinity, uint.MaxValue)]
    [InlineData(double.NegativeInfinity, 0u)]
    [InlineData(-1.0, 0u)]
    [InlineData(4294967295.0, uint.MaxValue)]
    [InlineData(4294967296.0, uint.MaxValue)]
    [InlineData(1e300, uint.MaxValue)]
    [InlineData(7.9, 7u)]
    public void SaturatingToUInt32(double input, uint expected) =>
        Assert.Equal(expected, NumericConversion.SaturatingToUInt32(input));

    [Theory]
    [InlineData(double.NaN, 0UL)]
    [InlineData(double.PositiveInfinity, ulong.MaxValue)]
    [InlineData(double.NegativeInfinity, 0UL)]
    [InlineData(-1.0, 0UL)]
    [InlineData(18446744073709551616.0, ulong.MaxValue)]
    [InlineData(1e300, ulong.MaxValue)]
    [InlineData(9223372036854775808.0, 9223372036854775808UL)]
    public void SaturatingToUInt64(double input, ulong expected) =>
        Assert.Equal(expected, NumericConversion.SaturatingToUInt64(input));
}
