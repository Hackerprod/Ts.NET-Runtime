using System.Globalization;
using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

/// <summary>RT-33: number-to-string must not depend on the host culture.</summary>
public sealed class NumberToStringInvariantCultureTests
{
    private static readonly string[] Cultures = ["es-ES", "de-DE", "fr-FR", "sv-SE", "ar-SA", "en-US"];

    private static readonly (string Body, string Expected)[] Rows =
    [
        ("const q = 3.5; return '' + q;", "3.5"),
        ("const o: any = {1.5: 'a', 1e21: 'b', 0.1: 'z'}; return Object.keys(o).join('|');", "1.5|1e+21|0.1"),
        ("return '' + 123 + '|' + 0x10 + '|' + 1_000 + '|' + 5u64 + '|' + (-7i64) + '|' + 0.5e1;", "123|16|1000|5|-7|5"),
        ("const b = -5n; const c = -123456789012345678901234567890n; return '' + b + '|' + c;", "-5|-123456789012345678901234567890"),
        ("const q = 3.5; return `${q}`;", "3.5"),
        ("return '' + (1/0);", "Infinity"),
        ("return '' + (-1/0);", "-Infinity"),
        ("return '' + (0/0);", "NaN"),
        ("return '' + (-0) + `${-0}`;", "00"),
        ("return '' + 1e21;", "1e+21"),
        ("return '' + 1e-7;", "1e-7"),
        ("return '' + 0.000001;", "0.000001"),
        ("return '' + 1e20;", "100000000000000000000"),
        ("return '' + 1.2345678901234568e20;", "123456789012345680000"),
        ("const a = 0.1; const b = 0.2; return '' + (a + b);", "0.30000000000000004"),
        ("return '' + 5e-324;", "5e-324"),
        ("return '' + 1.7976931348623157e308;", "1.7976931348623157e+308"),
        ("return '' + Number.MAX_VALUE + '|' + Number.MIN_VALUE + '|' + Number.EPSILON;", "1.7976931348623157e+308|5e-324|2.220446049250313e-16"),
        ("return '' + Math.PI + '|' + Math.sqrt(2);", "3.141592653589793|1.4142135623730951"),
        ("return '' + Math.min();", "Infinity"),
        ("const i: int32 = -5; return '' + i + `${i}`;", "-5-5"),
        ("const i: int64 = -5i64; return '' + i + `${i}`;", "-5-5"),
        ("const i = -12345678901234567890n; return '' + i + `${i}`;", "-12345678901234567890-12345678901234567890"),
        ("let s = 'v='; s += 2.5; s += 1/0; return s;", "v=2.5Infinity"),
        ("const d: decimal = 3.7500m; return '' + d + '|' + `${d}` + '|' + String(d) + '|' + JSON.stringify(d) + '|' + [d].join();", "3.7500|3.7500|3.7500|3.7500|3.7500"),
        ("const d: decimal = -3.75m; return '' + d;", "-3.75"),
        ("const d: decimal = 3.7500m; const e: decimal = d * 2m; return '' + e;", "7.5000"),
        ("return [1/0, -(1/0), 0/0, 1.5, 1e21].join();", "Infinity,-Infinity,NaN,1.5,1e+21"),
        ("return String(1/0) + String(3.5);", "Infinity3.5"),
        ("return JSON.stringify([3.5, 1/0, 1e21, 1e-7]);", "[3.5,null,1e+21,1e-7]"),
        ("const o: any = {}; o[1e21] = 1; o[1e-7] = 2; o[1.5] = 3; return Object.keys(o).join('|');", "1e+21|1e-7|1.5"),
        ("try { throw 3.5; } catch (e) { return '' + e; } return '';", "3.5"),
        ("const e: any = new Error('v=' + 1.5); return e.message;", "v=1.5"),
        ("return `a=${1/3}`;", "a=0.3333333333333333"),
        ("return '' + (parseFloat('3.5') * 2) + '|' + (Number('3.5') * 2) + '|' + (JSON.parse('3.5') * 2) + '|' + parseFloat('3,5') + '|' + Number('1,5') + '|' + parseFloat('1.5e3') + '|' + Number(' 2.5 ');", "7|7|7|3|NaN|1500|2.5"),
        ("return JSON.parse('[1.5,2e-7,1E21]').join('|');", "1.5|2e-7|1e+21"),
    ];

    private static readonly (string Source, string Expected)[] CompileTimeSources =
    [
        ("type T = [int32, string]; type E = T[1]; function main(): any { const e: E = 'q'; return e; }", "q"),
        ("type T = [int32, string]; function main(): any { const t: T = [1, 'a']; return t[1]; }", "a"),
        ("type K = 1.5; function main(): any { const k: K = 1.5; return '' + k; }", "1.5"),
    ];

    public static TheoryData<string, int> CompileTimeCases()
    {
        var data = new TheoryData<string, int>();
        foreach (var culture in Cultures)
            for (int i = 0; i < CompileTimeSources.Length; i++) data.Add(culture, i);
        return data;
    }

    // Compile (parse, bind, IR) AND execute inside the culture: compile-time sites (literal types and keys) leak otherwise.
    [Theory, MemberData(nameof(CompileTimeCases))]
    public void CompileTimeLiteralTypesAreCultureInvariant(string culture, int row) =>
        Assert.Equal(CompileTimeSources[row].Expected, Run(culture, () => Execute(CompileTimeSources[row].Source)));

    // Binder diagnostics quote numeric literals (TsLiteralType.Name); they must not use the host separator.
    [Theory]
    [InlineData("es-ES")] [InlineData("sv-SE")] [InlineData("ar-SA")] [InlineData("en-US")]
    public void BinderDiagnosticsQuoteNumbersInvariantly(string culture)
    {
        string message = Run(culture, () =>
        {
            var parser = new Parser(new Lexer("function main(): any { const f: float32 = 0.1; return 1e-7 as string; }").Tokenize());
            var binder = new Binder();
            binder.Bind(parser.Parse());
            return string.Join("\n", binder.Diagnostics.All.Select(d => d.ToString()));
        });
        Assert.Contains("0.1", message);
        Assert.DoesNotContain("0,1", message);
        Assert.DoesNotContain("1E-07", message);
    }

    // Marshaller range errors print the script number (double and decimal branches) with the invariant formatter.
    [Theory]
    [InlineData("es-ES")] [InlineData("sv-SE")] [InlineData("ar-SA")] [InlineData("en-US")]
    public void MarshallerRangeMessagesAreInvariant(string culture)
    {
        string text = Run(culture, () =>
        {
            var a = Assert.Throws<OverflowException>(() => TypeSharp.Interop.Marshalling.Marshaller.ToManaged(TsValue.FromFloat64(-2147483649.5), typeof(int))).Message;
            var b = Assert.Throws<OverflowException>(() => TypeSharp.Interop.Marshalling.Marshaller.ToManaged(TsValue.FromFloat64(1e30), typeof(int))).Message;
            return a + "|" + b;
        });
        Assert.Equal("Script number -2147483649 is outside the range of Int32|Cannot convert script number 1e+30 to Int32", text);
    }

    public static TheoryData<string, int> Cases()
    {
        var data = new TheoryData<string, int>();
        foreach (var culture in Cultures)
            for (int i = 0; i < Rows.Length; i++) data.Add(culture, i);
        return data;
    }

    [Theory, MemberData(nameof(Cases))]
    public void ScriptNumbersPrintLikeJs(string culture, int row)
    {
        var (body, expected) = Rows[row];
        Assert.Equal(expected, Run(culture, () => Execute("function main(): any { " + body + " }")));
    }

    public static TheoryData<string, int> Float32Cases()
    {
        var data = new TheoryData<string, int>();
        foreach (var culture in Cultures) for (int i = 0; i < 4; i++) data.Add(culture, i);
        return data;
    }

    // float32 characterization (RT-33 only fixes culture/exponent layout; per-site digit choice is a pre-existing inconsistency, see proposal): template/join narrow; any-typed concat (Plus path), String(), JSON widened.
    [Theory, MemberData(nameof(Float32Cases))]
    public void Float32KeepsPerSiteDigitChoiceUnderEveryCulture(string culture, int row)
    {
        (float Value, string Expected)[] rows = [(0.1f * 3f, "0.30000001192092896|0.3|0.30000001192092896|0.30000001192092896|0.3"), (1e-7f, "1.0000000116860974e-7|1e-7|1.0000000116860974e-7|1.0000000116860974e-7|1e-7"), (1e10f, "10000000000|10000000000|10000000000|10000000000|10000000000"), (0.5f, "0.5|0.5|0.5|0.5|0.5")];
        string actual = Run(culture, () => Execute("function main(g: any): any { return '' + g + '|' + `${g}` + '|' + String(g) + '|' + JSON.stringify(g) + '|' + [g].join(); }", [new TsFloat32Value(rows[row].Value)]));
        Assert.Equal(rows[row].Expected, actual);
    }

    [Theory, InlineData("es-ES"), InlineData("sv-SE"), InlineData("ar-SA")]
    public void Float32NonFiniteConcat(string culture) =>
        Assert.Equal("InfinityNaN-Infinity", Run(culture, () => Execute("function main(a: any, b: any, c: any): any { return '' + a + b + c; }", [new TsFloat32Value(float.PositiveInfinity), new TsFloat32Value(float.NaN), new TsFloat32Value(float.NegativeInfinity)])));

    [Theory]
    [InlineData("es-ES")] [InlineData("de-DE")] [InlineData("fr-FR")] [InlineData("sv-SE")] [InlineData("ar-SA")]
    public void HostCarriersPrintInvariant(string culture)
    {
        string actual = Run(culture, () => string.Join("|",
            TsValue.FromFloat64(3.5).ToString(), TsValue.FromFloat32(0.5f).ToString(),
            TsValue.FromDecimal(3.5000m).ToString(), TsValue.FromFloat64(double.PositiveInfinity).ToString(),
            TsValue.FromFloat64(double.NaN).ToString(), TsValue.FromFloat64(-1e-7).ToString(),
            new TsInt32Value(-5).ToString(), new TsInt64Value(-5).ToString(),
            TsValue.FromFloat64(-0d).ToString(), TsValue.FromFloat32(float.MaxValue).ToString()));
        Assert.Equal("3.5|0.5|3.5000|Infinity|NaN|-1e-7|-5|-5|0|3.4028235e+38", actual);
    }

    [Theory]
    [InlineData("es-ES")] [InlineData("sv-SE")] [InlineData("ar-SA")]
    public void FormatterMatchesEcmaNumberToString(string culture)
    {
        (double, string)[] doubles =
        [
            (1e21, "1e+21"), (1e-7, "1e-7"), (123456789012345680000d, "123456789012345680000"), (0.000001, "0.000001"),
            (1.5e300, "1.5e+300"), (-1e-7, "-1e-7"), (4.35, "4.35"), (0.1 + 0.2, "0.30000000000000004"),
            (100, "100"), (1e100, "1e+100"), (9007199254740992d, "9007199254740992"), (-0d, "0"),
            (5e-324, "5e-324"), (double.MaxValue, "1.7976931348623157e+308"), (999999999999999900000d, "999999999999999900000"),
            (1e22, "1e+22"), (9.5e-7, "9.5e-7"), (5e-7, "5e-7"), (2e-6, "0.000002"),
            (2.2250738585072014e-308, "2.2250738585072014e-308"), (-3.5, "-3.5"), (1e15, "1000000000000000"),
            (123456789.125, "123456789.125"), (double.NaN, "NaN"), (double.NegativeInfinity, "-Infinity"),
        ];
        (float, string)[] floats =
        [
            (1e-7f, "1e-7"), (1e10f, "10000000000"), (float.MaxValue, "3.4028235e+38"), (16777216f, "16777216"),
            (0.3f, "0.3"), (float.NaN, "NaN"), (float.PositiveInfinity, "Infinity"), (float.NegativeInfinity, "-Infinity"),
            (-0f, "0"), (1e21f, "1e+21"), (1.5f, "1.5"), (-2.5e-5f, "-0.000025"),
        ];
        Run(culture, () =>
        {
            foreach (var (value, text) in doubles) Assert.Equal(text, NumberFormatting.ToJsString(value));
            foreach (var (value, text) in floats) Assert.Equal(text, NumberFormatting.ToJsString(value));
            return "";
        });
    }

    private static T Run<T>(string cultureName, Func<T> action)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        switch (cultureName)
        {
            case "es-ES": case "de-DE": case "fr-FR": Assert.Equal(",", culture.NumberFormat.NumberDecimalSeparator); break;
            case "sv-SE": Assert.Equal("−", culture.NumberFormat.NegativeSign); break;
            case "ar-SA": Assert.NotEqual("NaN", culture.NumberFormat.NaNSymbol); Assert.NotEqual("-", culture.NumberFormat.NegativeSign); break;
        }
        var previous = CultureInfo.CurrentCulture;
        var previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            return action();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }

    private static string Execute(string source, TsValue[]? args = null)
    {
        var parser = new Parser(new Lexer(source).Tokenize());
        var syntax = parser.Parse();
        var binder = new Binder();
        var bound = binder.Bind(syntax);
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var code = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(code);
        var result = new Vm().Execute(code, "main", args ?? []);
        return Assert.IsType<TsStringValue>(result).Value;
    }
}
