using System.Reflection;
using TypeSharp.IR;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Context = TypeSharp.VM.Interpreter.ExecutionContext;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

public sealed class NativeDateLocalMutationTests
{
    private static bool NewYork => TimeZoneInfo.Local.Id == "America/New_York";

    [Fact]
    public void InvalidLocalSeedOnlyRecoversWithSetFullYear()
    {
        foreach (string name in new[] { "setDate", "setMonth", "setFullYear", "setHours", "setMinutes",
            "setSeconds", "setMilliseconds" })
        {
            string expected = name == "setFullYear"
                ? NewYork ? "[946702800000,946702800000]" : "[946684800000,946684800000]"
                : "[NaN,NaN]";
            Assert.Equal(expected, Run($$"""
                const d: any = new Date(NaN);
                const x = d.{{name}}({{(name == "setFullYear" ? 2000 : 1)}});
                return [x,d.getTime()];
                """));
        }
        Assert.Equal("[NaN,NaN,NaN,NaN,NaN,NaN]", Run("""
            const a: any = new Date(0);
            const b: any = new Date(NaN);
            const c = new Date(0);
            return [a.setDate(),a.getTime(),b.setFullYear(),b.getTime(),c.setFullYear(2000,undefined),c.getTime()];
            """));
    }

    [Fact]
    public void LocalArgumentsUseEntrySnapshotAndSuppliedPositions()
    {
        Assert.Equal(NewYork
            ? """["EABR",1706933533456,1706933533456,NaN,777,1709352733456,NaN,1706674381456,NaN]"""
            : """["EABR",1706847133456,1706847133456,NaN,777,1709352733456,NaN,1706674381456,NaN]""", Run("""
            const d: any = new Date("2024-01-31T04:12:13.456Z");
            const invalid: any = new Date(NaN);
            const month = new Date(d);
            const seconds = new Date(d);
            let trace = "";
            const a = {valueOf:function(){ trace += "A"; d.setTime(111); return 1; }};
            const b = {valueOf:function(){ trace += "B"; return 2; }};
            const repair = {valueOf:function(){ trace += "R"; invalid.setTime(777); return 1; }};
            function extra(): any { trace += "E"; return { valueOf:function(){ trace += "!"; return 0; }}; }
            const x = d.setMonth(a,b,extra());
            const y = invalid.setDate(repair);
            return [trace,x,d.getTime(),y,invalid.getTime(),month.setMonth(1),month.setMonth(1,undefined),
                seconds.setSeconds(61),seconds.setSeconds(61,undefined)];
            """));
    }

    [Fact]
    public void OrdinaryLocalInverseAccountsContextAndKeepsUtcControls()
    {
        var vm = new Vm();
        using var context = vm.CreateContext();
        var pending = typeof(Context).GetProperty("PendingNativeStringBytes", BindingFlags.Instance | BindingFlags.NonPublic)!;
        pending.SetValue(context, 19L);
        var local = Compile("""
            const d = new Date("2024-03-09T07:30:00Z");
            return [d.setDate(10),d.getTime()];
            """);
        var utc = Compile("""
            const d = new Date("2024-03-09T07:30:00Z");
            return [d.setUTCDate(10),d.getTime()];
            """);
        Assert.Equal("[1710055800000,1710055800000]", Show(vm.Execute(utc,"main",context: context)));
        long beforeLocal = context.InstructionCount;
        Assert.Equal("[1710055800000,1710055800000]", Show(vm.Execute(local,"main",context: context)));
        Assert.True(context.InstructionCount - beforeLocal > beforeLocal);
        Assert.Equal(19L, pending.GetValue(context));

        Assert.Equal(NewYork ? """[NaN,NaN,NaN,NaN,NaN,NaN,"ordinary marker",777]"""
            : """[-8640000000000000,-8640000000000000,8640000000000000,8640000000000000,NaN,NaN,"ordinary marker",777]""",
            Show(vm.Execute(Compile("""
                const lo = new Date(-8640000000000000);
                const hi = new Date(8640000000000000);
                const bad = new Date(NaN);
                const live: any = new Date(777);
                const boom = {valueOf:function(){throw "ordinary marker";}};
                let error: any = "";
                try { live.setMonth(boom); } catch (e) { error = e; }
                return [lo.setDate(20),lo.getTime(),hi.setMilliseconds(0),hi.getTime(),bad.setHours(1),
                    bad.getTime(),error,live.getTime()];
                """), "main", context: context)));
        Assert.Equal(19L, pending.GetValue(context));

        if (NewYork)
            Assert.Equal("[NaN,NaN,NaN,NaN,NaN,NaN]", Run("""
                const projected = new Date("0001-01-01T00:00:00Z");
                const inverse = new Date("9999-12-29T04:00:00Z");
                const normalized = new Date(0);
                return [projected.setDate(2),projected.getTime(),inverse.setFullYear(9999,11,31),inverse.getTime(),
                    normalized.setFullYear(10000),normalized.getTime()];
                """));
        var zero = Assert.IsType<TsFloat64Value>(vm.Execute(Compile(
            "return new Date(0).setMilliseconds(-0.5);"), "main", context: context));
        Assert.Equal(0L, BitConverter.DoubleToInt64Bits(zero.Value));
        Assert.Equal("[7,7,0,0,0,0,0,0,0,0,0,NaN]", Run("""
            const d = new Date(0);
            const time = d.setTime(7);
            const ms = d.getUTCMilliseconds();
            d.setTime(0);
            return [time,ms,d.setUTCFullYear(1970),d.setUTCMonth(0),d.setUTCDate(1),d.setUTCHours(0),
                d.setUTCMinutes(0),d.setUTCSeconds(0),d.setUTCMilliseconds(0),Date.UTC(1970,0,1),
                Date.parse("1970-01-01T00:00:00Z"),new Date(NaN).getDate()];
            """));
    }

    private static string Run(string body) => Show(new Vm().Execute(Compile(body), "main"));

    private static BytecodeModule Compile(string body)
    {
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(
            "function main(): any { " + body + " }").Tokenize());
        var binder = new TypeSharp.Semantics.Binder.Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        return BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
    }

    private static string Show(TsValue? value) => value switch
    {
        TsArrayValue array => "[" + string.Join(",", Enumerable.Range(0, array.Value.Count).Select(i => Show(array.Value.Get(i)))) + "]",
        TsStringValue text => System.Text.Json.JsonSerializer.Serialize(text.Value),
        _ => value?.ToString() ?? "<null CLR>"
    };
}
