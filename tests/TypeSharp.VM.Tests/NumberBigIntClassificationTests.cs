using System.Numerics;
using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

// GC-04: Int32/Int64/Float32/Float64/Decimal are JS number; UInt64/BigInt are JS bigint.
public sealed class NumberBigIntClassificationTests
{
    private static readonly (string Name, TsValue Value, bool Big)[] Fives =
    [
        ("int32", TsValue.FromInt32(5), false),
        ("int64", TsValue.FromInt64(5L), false),
        ("float32", TsValue.FromFloat32(5f), false),
        ("float64", TsValue.FromFloat64(5d), false),
        ("decimal", TsValue.FromDecimal(5m), false),
        ("uint64", TsValue.FromUInt64(5UL), true),
        ("bigint", TsValue.FromBigInt(new BigInteger(5)), true),
    ];

    public static IEnumerable<object[]> Pairs() =>
        from l in Fives from r in Fives select new object[] { l.Name, r.Name };

    private static TsValue Five(string name) => Fives.First(f => f.Name == name).Value;
    private static bool IsBig(string name) => Fives.First(f => f.Name == name).Big;

    [Theory]
    [MemberData(nameof(Pairs))]
    public void EqualityAndOrderingFollowClasses(string left, string right)
    {
        var a = Five(left);
        var b = Five(right);
        bool sameClass = IsBig(left) == IsBig(right);
        Assert.Equal(sameClass, Run("a === b", a, b));
        Assert.Equal(!sameClass, Run("a !== b", a, b));
        Assert.True(Run("a == b", a, b));
        Assert.False(Run("a != b", a, b));
        Assert.False(Run("a < b", a, b));
        Assert.True(Run("a <= b", a, b));
        Assert.True(Run("a >= b", a, b));
        Assert.False(Run("a > b", a, b));
    }

    [Fact]
    public void Int64And2Pow63BoundariesAreExact()
    {
        var two63 = TsValue.FromFloat64(9223372036854775808d);
        var minus63 = TsValue.FromFloat64(-9223372036854775808d);
        Assert.True(Run("a < b", TsValue.FromInt64(long.MaxValue), two63));
        Assert.False(Run("a === b", TsValue.FromInt64(long.MaxValue), two63));
        Assert.True(Run("a === b", TsValue.FromInt64(long.MinValue), minus63));
        Assert.True(Run("a > b", two63, TsValue.FromInt64(long.MaxValue)));
        Assert.True(Run("a < b", TsValue.FromInt64(long.MaxValue), TsValue.FromFloat64(double.PositiveInfinity)));
        Assert.True(Run("a > b", TsValue.FromInt64(long.MinValue), TsValue.FromFloat64(double.NegativeInfinity)));
    }

    [Fact]
    public void NaNIsUnorderedAndInfinityOrdersAgainstBigint()
    {
        var nan = TsValue.FromFloat64(double.NaN);
        foreach (var f in Fives)
        {
            foreach (var op in new[] { "a < b", "a <= b", "a > b", "a >= b", "a === b", "a == b" })
            {
                Assert.False(Run(op, f.Value, nan));
                Assert.False(Run(op, nan, f.Value));
            }
            Assert.True(Run("a != b", f.Value, nan));
        }
        var five = TsValue.FromBigInt(new BigInteger(5));
        Assert.True(Run("a < b", five, TsValue.FromFloat64(double.PositiveInfinity)));
        Assert.False(Run("a == b", five, TsValue.FromFloat64(double.PositiveInfinity)));
        Assert.False(Run("a == b", five, TsValue.FromFloat64(1.5)));
        Assert.True(Run("a > b", five, TsValue.FromFloat64(1.5)));
        Assert.True(Run("a < b", TsValue.FromFloat64(1.5), five));
    }

    [Fact]
    public void DecimalComparesExactlyAgainstInt64()
    {
        const long big = 9007199254740993L;
        Assert.True(Run("a === b", TsValue.FromDecimal(big), TsValue.FromInt64(big)));
        Assert.False(Run("a === b", TsValue.FromDecimal(big), TsValue.FromFloat64(9007199254740992d)));
        Assert.False(Run("a === b", TsValue.FromInt64(big), TsValue.FromFloat64(9007199254740992d)));
        Assert.True(Run("a > b", TsValue.FromInt64(big), TsValue.FromFloat64(9007199254740992d)));
    }

    [Fact]
    public void BigintIsolatedFromNumbersExceptLooseAndRelational()
    {
        Assert.False(Run("a === b", TsValue.FromUInt64(76561198000000000UL), TsValue.FromInt64(76561198000000000L)));
        Assert.True(Run("a == b", TsValue.FromUInt64(76561198000000000UL), TsValue.FromInt64(76561198000000000L)));
        Assert.True(Run("a === b", TsValue.FromUInt64(5UL), TsValue.FromBigInt(5)));
    }

    // Rule R: every *_I64 handler given a UInt64/BigInt operand computes in BigInteger.
    // Static int64 code receives untyped carriers from host entry, so the handlers see them.
    [Theory]
    [InlineData("a + b", "12")]
    [InlineData("a - b", "2")]
    [InlineData("a * b", "35")]
    [InlineData("a / b", "1")]
    [InlineData("a % b", "2")]
    [InlineData("a & b", "5")]
    [InlineData("a | b", "7")]
    [InlineData("a ^ b", "2")]
    public void Int64BinaryHandlersReturnBigIntForBigintOperands(string expression, string expected)
    {
        var module = Compile(expression, "int64");
        foreach (var a in new[] { TsValue.FromUInt64(7UL), TsValue.FromBigInt(7) })
        {
            var result = Assert.IsType<TsBigIntValue>(new Vm().Execute(module, "main", [a, TsValue.FromInt64(5L)]));
            Assert.Equal(BigInteger.Parse(expected), result.Value);
        }
    }

    [Theory]
    [InlineData("-a", "-7")]
    [InlineData("~a", "-8")]
    [InlineData("a << 2", "28")]
    [InlineData("a >> 1", "3")]
    public void Int64UnaryAndShiftHandlersReturnBigIntForBigintOperands(string expression, string expected)
    {
        var module = Compile(expression, "int64");
        foreach (var a in new[] { TsValue.FromUInt64(7UL), TsValue.FromBigInt(7) })
        {
            var result = Assert.IsType<TsBigIntValue>(new Vm().Execute(module, "main", [a, TsValue.FromInt64(5L)]));
            Assert.Equal(BigInteger.Parse(expected), result.Value);
        }
    }

    [Theory]
    [InlineData("a == b", false)]
    [InlineData("a != b", true)]
    [InlineData("a < b", false)]
    [InlineData("a <= b", false)]
    [InlineData("a > b", true)]
    [InlineData("a >= b", true)]
    public void Int64CompareHandlersUseExactBigintOrdering(string expression, bool expected)
    {
        var module = Compile(expression, "int64");
        var result = new Vm().Execute(module, "main", [TsValue.FromUInt64(ulong.MaxValue), TsValue.FromInt64(5L)]);
        Assert.Equal(expected, Assert.IsType<TsBoolValue>(result).Value);
    }

    [Fact]
    public void Int64BigintDivisionByZeroIsCatchableRangeError()
    {
        var module = Compile("a / b", "int64");
        var ex = Assert.ThrowsAny<Exception>(() => new Vm().Execute(module, "main", [TsValue.FromBigInt(7), TsValue.FromInt64(0L)]));
        Assert.Contains("Division by zero", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StaticInt64DividesLikeNumber()
    {
        var module = Compile("a / b", "int64");
        Assert.Equal(2.5d, Assert.IsType<TsFloat64Value>(new Vm().Execute(module, "main", [TsValue.FromInt64(5L), TsValue.FromInt64(2L)])).Value);
        Assert.Equal(2L, Assert.IsType<TsInt64Value>(new Vm().Execute(module, "main", [TsValue.FromInt64(4L), TsValue.FromInt64(2L)])).Value);
        Assert.Equal(double.PositiveInfinity, Assert.IsType<TsFloat64Value>(new Vm().Execute(module, "main", [TsValue.FromInt64(5L), TsValue.FromInt64(0L)])).Value);
    }

    [Fact]
    public void AnyArithmeticCarriersMatchSpecification()
    {
        var i3 = TsValue.FromInt32(3);
        var i2 = TsValue.FromInt32(2);
        Assert.Equal(5d, Assert.IsType<TsFloat64Value>(Exec("a + b", i3, i2)).Value);
        Assert.Equal(1L, Assert.IsType<TsInt64Value>(Exec("a - b", i3, i2)).Value);
        Assert.Equal(1.5d, Assert.IsType<TsFloat64Value>(Exec("a / b", i3, i2)).Value);
        Assert.Equal(2L, Assert.IsType<TsInt64Value>(Exec("a / b", TsValue.FromInt32(4), i2)).Value);
        Assert.Equal(-3d, Assert.IsType<TsFloat64Value>(Exec("-a", i3, i2)).Value);
        Assert.Equal(4, Assert.IsType<TsInt32Value>(Exec("let q: any = a; q++; return q;", i3, i2, statement: true)).Value);
        Assert.Equal(double.PositiveInfinity, Assert.IsType<TsFloat64Value>(Exec("a / b", i3, TsValue.FromInt32(0))).Value);
        Assert.Equal(2.5d, Assert.IsType<TsFloat64Value>(Exec("a / b", TsValue.FromInt64(5L), i2)).Value);
    }

    [Fact]
    public void StringPlusBigintConcatenatesDecimalText()
    {
        Assert.Equal("a5", Assert.IsType<TsStringValue>(Exec("a + b", TsValue.FromString("a"), TsValue.FromBigInt(5))).Value);
        Assert.Equal("5a", Assert.IsType<TsStringValue>(Exec("a + b", TsValue.FromBigInt(5), TsValue.FromString("a"))).Value);
        Assert.Equal("a76561198000000000", Assert.IsType<TsStringValue>(Exec("a + b", TsValue.FromString("a"), TsValue.FromUInt64(76561198000000000UL))).Value);
        Assert.Equal("18446744073709551615a", Assert.IsType<TsStringValue>(Exec("a + b", TsValue.FromUInt64(ulong.MaxValue), TsValue.FromString("a"))).Value);
    }

    [Fact]
    public void UInt64MaxPlusOneDoesNotWrap()
    {
        var r = Assert.IsType<TsBigIntValue>(Exec("a + b", TsValue.FromUInt64(ulong.MaxValue), TsValue.FromInt32(1)));
        Assert.Equal(new BigInteger(ulong.MaxValue) + 1, r.Value);
        Assert.True(Run("a > b", TsValue.FromUInt64(ulong.MaxValue), TsValue.FromInt32(5)));
    }

    private static bool Run(string expression, TsValue a, TsValue b) =>
        Assert.IsType<TsBoolValue>(Exec(expression, a, b)).Value;

    private static TsValue Exec(string expression, TsValue a, TsValue b, bool statement = false) =>
        new Vm().Execute(Compile(expression, "any", statement), "main", [a, b]);

    private static BytecodeModule Compile(string expression, string paramType, bool statement = false)
    {
        string body = statement ? expression : $"return {expression};";
        var tokens = new Lexer($"function main(a: {paramType}, b: {paramType}): any {{ {body} }}").Tokenize();
        var parser = new Parser(tokens);
        var binder = new Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.DoesNotContain(tokens, token => token.Kind == TokenKind.Error);
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var module = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(module);
        return module;
    }
}
