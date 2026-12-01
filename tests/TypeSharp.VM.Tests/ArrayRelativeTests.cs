using TypeSharp.IR;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.VM.Tests;

public sealed class ArrayRelativeTests
{
    [Theory]
    [InlineData("number[]")]
    [InlineData("any")]
    public void CopyChargesEachVisitedSlotAndNotACoercedEmptyRange(string receiverType)
    {
        var image = Compile($$"""
            function copy(a: {{receiverType}}, end: number): any { return a.copyWithin(1, 0, end); }
            """);
        var array = new TsArray();
        array.Set(0, TsValue.FromInt32(7));
        array.Set(511, TsValue.FromInt32(9));
        var receiver = new TsArrayValue(array);
        var low = new Interpreter.Interpreter(new VMRuntimeLimits { MaximumInstructions = 32 });
        var enough = new Interpreter.Interpreter(new VMRuntimeLimits { MaximumInstructions = 1024 });

        Assert.Same(receiver, low.Execute(image, "copy", [receiver, TsValue.FromInt32(0)]));
        var error = Assert.Throws<InvalidOperationException>(() => low.Execute(image, "copy", [receiver, TsValue.FromInt32(511)]));
        Assert.Equal("Execution limit exceeded", error.Message);
        Assert.True(array.IsHole(511)); // Visited and deleted a hole's destination before hitting the limit.
        Assert.True(array.IsHole(1));   // A partially executed backwards copy has not reached the first slot.
        Assert.Same(receiver, enough.Execute(image, "copy", [receiver, TsValue.FromInt32(511)]));
        Assert.Equal(7, Assert.IsType<TsInt32Value>(array.Get(1)).Value);
    }

    [Theory]
    [InlineData("at(0)")]
    [InlineData("copyWithin(0, 1)")]
    public void ABindingTypedAsArrayRejectsANonArrayReceiver(string call)
    {
        var image = Compile($$"""
            function run(a: number[]): string {
                try { a.{{call}}; }
                catch (e) { return (e as any).name; }
                return "not thrown";
            }
            """);
        var vm = new Interpreter.Interpreter();
        Assert.Equal("TypeError", Assert.IsType<TsStringValue>(vm.Execute(image, "run", [TsValue.FromString("abc")])).Value);
    }

    [Fact]
    public void DecimalTruncatesBeforeWideningAndMissingPositionsUseZeroOrLength()
    {
        var image = Compile("""
            function relative(a: readonly number[], p: any): number | undefined { return a.at(p); }
            function omitted(a: readonly number[]): number | undefined { return a.at(); }
            function copy(a: number[], p: any): number[] { return a.copyWithin(p); }
            function allOmitted(a: number[]): number[] { return a.copyWithin(); }
            """);
        var a = new TsArray();
        foreach (int x in new[] { 7, 8, 9 })
            a.Add(TsValue.FromInt32(x));
        var receiver = new TsArrayValue(a);
        var vm = new Interpreter.Interpreter();
        var decimalIndex = TsValue.FromDecimal(1.9999999999999999999999999999m);
        Assert.Equal(8, Assert.IsType<TsInt32Value>(vm.Execute(image, "relative", [receiver, decimalIndex])).Value);
        Assert.Equal(7, Assert.IsType<TsInt32Value>(vm.Execute(image, "omitted", [receiver])).Value);
        Assert.Same(receiver, vm.Execute(image, "allOmitted", [receiver]));
        Assert.Same(receiver, vm.Execute(image, "copy", [receiver, decimalIndex]));
        Assert.Equal(new[] { 7, 7, 8 }, Enumerable.Range(0, 3).Select(i => Assert.IsType<TsInt32Value>(a.Get(i)).Value));
    }

    [Fact]
    public void AReentrantHookUsesIndependentBoundsAndDoesNotCoerceSurplusOperands()
    {
        var image = Compile("""
            function main(): string {
                let trace = "";
                const a = [10,20,30];
                const b: any = [1,2];
                const target = { valueOf: () => {
                    trace += "T";
                    b.copyWithin(0,1);
                    a.push(b.at(0));
                    return -1;
                } };
                const start = { valueOf: () => { trace += "S"; return 0; } };
                const extra = () => { trace += "A"; return { valueOf: () => { trace += "X"; return 0; } }; };
                const same = a.copyWithin(target,start,undefined,extra()) === a;
                return a.join("|") + ":" + trace + ":" + String(same);
            }
            """);
        Assert.Equal("10|20|10|2:ATS:true", Assert.IsType<TsStringValue>(new Interpreter.Interpreter().Execute(image, "main")).Value);
    }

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
