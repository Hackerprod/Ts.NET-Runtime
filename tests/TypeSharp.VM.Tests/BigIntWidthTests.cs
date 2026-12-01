using System.Numerics;
using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Vm = TypeSharp.VM.Interpreter.Interpreter;
using VmContext = TypeSharp.VM.Interpreter.ExecutionContext;

namespace TypeSharp.VM.Tests;

public sealed class BigIntWidthTests
{
    [Fact]
    public void FittingWidthUsesExistingCarrierAndBudgetFailureDoesNotLeaveScratch()
    {
        var module = Compile("return BigInt.asUintN(width, value);");
        var limits = new VMRuntimeLimits { MaximumMemoryBytes = 4096 };
        var vm = new Vm(limits);
        var heap = new TsHeap(limits.MaximumMemoryBytes);
        using var context = new VmContext(limits, heap);
        var value = TsValue.FromBigInt(17);
        Assert.Same(value, vm.Execute(module, "main", [TsValue.FromFloat64(9007199254740991d), value], context));
        long before = context.Heap.LogicalBytes;
        var fault = Assert.Throws<InvalidOperationException>(() => vm.Execute(module, "main",
            [TsValue.FromInt32(32768), TsValue.FromBigInt(-1)], context));
        Assert.Contains("Memory limit exceeded", fault.Message, StringComparison.Ordinal);
        Assert.Equal(before, context.Heap.LogicalBytes);
        Assert.Equal(new BigInteger(255), Assert.IsType<TsBigIntValue>(vm.Execute(module, "main",
            [TsValue.FromInt32(8), TsValue.FromBigInt(-1)], context)).Value);
    }

    [Fact]
    public void NumericValueCarriersRemainRejectedEvenAtZeroWidth()
    {
        var module = Compile("try { return BigInt.asIntN(width, value); } catch (e: any) { return e.name; }");
        var vm = new Vm();
        foreach (var value in new[] { TsValue.FromDecimal(17m), TsValue.FromInt64(17L),
                     TsValue.FromUInt64(17UL), TsValue.FromFloat32(17f), TsValue.FromFloat64(17d), TsValue.FromInt32(17) })
            Assert.Equal("TypeError", Assert.IsType<TsStringValue>(vm.Execute(module, "main", [TsValue.FromInt32(0), value])).Value);
        Assert.Equal(BigInteger.Zero, Assert.IsType<TsBigIntValue>(vm.Execute(module, "main",
            [TsValue.Void, TsValue.FromString("-128")])).Value);
    }

    private static BytecodeModule Compile(string body)
    {
        var tokens = new Lexer($"function main(width: any, value: any): any {{ {body} }}").Tokenize();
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
