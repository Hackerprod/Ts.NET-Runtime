using System.Buffers.Binary;
using TypeSharp.IR;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.VM.Tests;

public sealed class ArraySearchFromIndexTests
{
    [Theory]
    [InlineData("includes", false, true, 0, 0, 0)]
    [InlineData("includes", true, true, 0, 0, 0)]
    [InlineData("indexOf", false, false, 0, 2, 2)]
    [InlineData("indexOf", true, false, 0, 2, 2)]
    [InlineData("lastIndexOf", false, false, 0, 2, -1)]
    [InlineData("lastIndexOf", true, false, 0, 2, -1)]
    public void OperandArityAndEvaluationOrderSurviveTheBytecodeRoundTrip(
        string method, bool erased, bool boolean, int missingNeedle, int missingOffset, int explicitOffset)
    {
        string receiverType = erased ? "any" : "ReadonlyArray<any>";
        var image = RoundTrip(Compile($$$"""
            let trace = "";
            function needle(): any { trace += "A"; return 7; }
            function offset(): any { trace += "B"; return {valueOf:()=>{trace += "V"; return 1;} }; }
            function extra(): any { trace += "C"; return {valueOf:()=>{trace += "X"; return -1;} }; }
            function one(a: {{{receiverType}}}): any { return a.{{{method}}}(); }
            function two(a: {{{receiverType}}}): any { return a.{{{method}}}(7); }
            function three(a: {{{receiverType}}}): any { return a.{{{method}}}(7, offset()); }
            function four(a: {{{receiverType}}}): any { return a.{{{method}}}(needle(), offset(), extra()); }
            function readTrace(): string { return trace; }
            """));
        var vm = new Interpreter.Interpreter();
        using var context = vm.CreateContext();
        var array = new TsArray();
        array.Add(TsValue.Void);
        array.Add(TsValue.FromInt32(8));
        array.Add(TsValue.FromInt32(7));
        var raw = new TsArrayValue(array);
        foreach (var (name, argc, expected) in new[] {
            ("one", 1, missingNeedle), ("two", 2, missingOffset), ("three", 3, explicitOffset), ("four", 4, explicitOffset) })
        {
            Assert.Equal((erased ? Opcodes.CallVirt : Opcodes.Call, erased ? method : "Array::" + method, argc),
                ReadCall(image, name, erased ? method : "Array::" + method));
            var result = vm.Execute(image, name, [raw], context);
            if (boolean)
                Assert.True(Assert.IsType<TsBoolValue>(result).Value);
            else
                Assert.Equal(expected, Assert.IsType<TsInt32Value>(result).Value);
        }
        Assert.Equal("BVABCV", Assert.IsType<TsStringValue>(vm.Execute(image, "readTrace", [], context)).Value);
    }

    [Theory]
    [InlineData("includes", "false", "true")]
    [InlineData("indexOf", "-1", "2")]
    [InlineData("lastIndexOf", "2", "2")]
    public void RealArrayBypassesBothWarmManagedSitesAndStringRouting(
        string method, string arrayResult, string stringResult)
    {
        var image = Compile($$$"""
            function warmManaged(r: any, n: any, p: any): any { return r.{{{method}}}(n,p); }
            function warmNative(r: any, n: any, p: any): any { return r.{{{method}}}(n,p); }
            function main(): string {
              class Other { {{{method}}}(n:any, p:any): string { return "managed:" + n + ":" + typeof p; } }
              const o = new Other();
              const a = [7,8,7,9];
              let trace = "";
              const p = {valueOf:()=>{trace += "V"; return 3;} };
              return [
                warmManaged(o,"first",p), warmManaged(a,7,p), warmManaged("4848","4",2), warmManaged(o,"last",p),
                warmNative(a,7,p), warmNative("4848","4",2), warmNative(o,"second",p), warmNative(a,7,p), trace
              ].join("|");
            }
            """);
        Assert.Equal($"managed:first:object|{arrayResult}|{stringResult}|managed:last:object|{arrayResult}|{stringResult}|managed:second:object|{arrayResult}|VVV",
            Assert.IsType<TsStringValue>(new Interpreter.Interpreter().Execute(image, "main")).Value);
    }

    [Fact]
    public void NestedSearchInOffsetHookDoesNotReplaceOuterBoundsOrReceiver()
    {
        var image = Compile("""
            function main(): string {
                const a: any[] = [1, 2];
                let trace = "";
                const offset = {
                    valueOf: () => {
                        trace += "A";
                        const b: any = [3, 4, 3];
                        const inner = b.lastIndexOf(3, {valueOf: () => {trace += "B"; return -1;}});
                        a[1] = 7;
                        a.push(7);
                        trace += inner;
                        return inner + 100;
                    }
                };
                const outer = a.lastIndexOf(7, offset);
                return String(outer) + "|" + String(a.length) + "|" + trace;
            }
            """);
        Assert.Equal("1|3|AB2", Assert.IsType<TsStringValue>(new Interpreter.Interpreter().Execute(image, "main")).Value);
    }

    [Theory]
    [InlineData("includes", true, false)]
    [InlineData("indexOf", false, false)]
    [InlineData("lastIndexOf", false, true)]
    public void ActualWorkLimitChargesOnlyVisitedSlotsIncludingHoles(
        string method, bool boolean, bool reverse)
    {
        var image = Compile($$$"""
            function scan(a: any[], n: any): any { return a.{{{method}}}(n); }
            function scanEmpty(a: any[]): any { return a.{{{method}}}(0, {valueOf:()=>{throw "unreachable";} }); }
            """);
        const int length = 512;
        var array = new TsArray();
        array.Set(length - 1, TsValue.FromInt32(7));
        array.Set(0, TsValue.FromInt32(7));
        var input = new TsArrayValue(array);
        var low = new Interpreter.Interpreter(new VMRuntimeLimits { MaximumInstructions = 32 });
        var normal = new Interpreter.Interpreter(new VMRuntimeLimits { MaximumInstructions = 1024 });
        Check(low.Execute(image, "scan", [input, TsValue.FromInt32(7)]), found: true);
        var error = Assert.Throws<InvalidOperationException>(() => low.Execute(image, "scan", [input, TsValue.FromInt32(6)]));
        Assert.Equal("Execution limit exceeded", error.Message);
        Check(normal.Execute(image, "scan", [input, TsValue.FromInt32(6)]), found: false);
        var empty = new TsArrayValue(new TsArray());
        Check(low.Execute(image, "scanEmpty", [empty]), found: false);

        void Check(TsValue? result, bool found)
        {
            if (boolean) Assert.Equal(found, Assert.IsType<TsBoolValue>(result).Value);
            else Assert.Equal(!found ? -1 : reverse ? length - 1 : 0, Assert.IsType<TsInt32Value>(result).Value);
        }
    }

    [Fact]
    public void DecimalPositionsTruncateBeforeWideningAndLegacyIntegerCarriersAreNumeric()
    {
        var image = Compile("""
            function forward(a: any[], p: any): number { return a.indexOf(7, p); }
            function reverse(a: any[], p: any): number { return a.lastIndexOf(7, p); }
            """);
        var array = new TsArray();
        array.Add(TsValue.FromInt32(7));
        array.Add(TsValue.FromInt32(7));
        TsValue a = new TsArrayValue(array);
        var vm = new Interpreter.Interpreter();
        Assert.Equal(1, Assert.IsType<TsInt32Value>(vm.Execute(image, "forward",
            [a, TsValue.FromDecimal(1.9999999999999999999999999999m)])).Value);
        Assert.Equal(1, Assert.IsType<TsInt32Value>(vm.Execute(image, "reverse",
            [a, TsValue.FromInt64(-1)])).Value);
        Assert.Equal(1, Assert.IsType<TsInt32Value>(vm.Execute(image, "forward",
            [a, TsValue.FromUInt64(1)])).Value);
    }

    [Fact]
    public void QualifiedVirtualCallRetainsItsLegacyContextlessOffset()
    {
        const string source = "function run(a: any[], p: any): number { return a.indexOf(7, p); }";
        var direct = Compile(source);
        var qualifiedVirtual = Compile(source);
        // Simulate the existing qualified virtual wire shape without changing
        // its receiver-first operands, which are also shared by direct CALL.
        var code = qualifiedVirtual.Functions[qualifiedVirtual.FunctionIndex["run"]].Instructions;
        for (int ip = 0; ip < code.Length; ip += OpcodeFormats.InstructionSize(code[ip]))
            if (code[ip] == Opcodes.Call) code[ip] = Opcodes.CallVirt;
        var restored = RoundTrip(qualifiedVirtual);
        Assert.Equal((Opcodes.CallVirt, "Array::indexOf", 3), ReadCall(restored, "run", "Array::indexOf"));

        var a = new TsArray();
        a.Add(TsValue.FromInt32(7));
        a.Add(TsValue.FromInt32(7));
        var offset = new TsArray();
        offset.Add(TsValue.FromInt32(1));
        TsValue[] operands = [new TsArrayValue(a), new TsArrayValue(offset)];
        var vm = new Interpreter.Interpreter();
        Assert.Equal(1, Assert.IsType<TsInt32Value>(vm.Execute(direct, "run", operands)).Value);
        Assert.Equal(0, Assert.IsType<TsInt32Value>(vm.Execute(restored, "run", operands)).Value);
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

    private static BytecodeModule RoundTrip(BytecodeModule image)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, image);
        stream.Position = 0;
        var restored = BytecodeSerializer.Deserialize(stream);
        BytecodeVerifier.Verify(restored);
        Assert.Equal(stream.Length, stream.Position);
        return restored;
    }

    private static (byte Opcode, string Target, int Argc) ReadCall(BytecodeModule image, string entry, string selector)
    {
        var function = image.Functions[image.FunctionIndex[entry]];
        var code = function.Instructions;
        var calls = new List<(byte, string, int)>();
        for (int ip = 0; ip < code.Length; ip += OpcodeFormats.InstructionSize(code[ip]))
        {
            byte opcode = code[ip];
            if (opcode is not (Opcodes.Call or Opcodes.CallVirt))
                continue;
            string target = function.StringConstants[BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(ip + 1))];
            if (target == selector)
                calls.Add((opcode, target, BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(ip + 5))));
        }
        return Assert.Single(calls);
    }
}
