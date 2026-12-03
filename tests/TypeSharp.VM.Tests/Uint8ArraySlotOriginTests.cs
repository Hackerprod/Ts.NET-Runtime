using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using Context = TypeSharp.VM.Interpreter.ExecutionContext;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

public sealed class Uint8ArraySlotOriginTests
{
    private const string Methods = """
        function make(): any { return new Derived(); }
        function take(p: any): any { return new Uint8Array([7,9]).at(p); }
        function acquire(p: any): Uint8Array { return new Uint8Array(p); }
        """;

    private static BytecodeModule Compile(string source)
    {
        var parser = new Parser(new Lexer(source).Tokenize());
        var syntax = parser.Parse();
        Assert.Empty(parser.Diagnostics);
        var binder = new Binder();
        var bound = binder.Bind(syntax);
        Assert.Empty(binder.Diagnostics.GetErrors());
        return BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
    }

    [Fact]
    public void SeparateAndCombinedProofsConsumeExactlyOneFrame()
    {
        var legacy = Compile("function plain(): number { return 1; }");
        var length = Compile("class Base { get length(): number { return 2; } } class Derived extends Base {}\n" + Methods);
        var slots = Compile("class Base { valueOf(): number { return 1; } } class Derived extends Base {}\n" + Methods);
        var both = Compile("class Base { valueOf(): number { return 1; } get length(): number { return 2; } } class Derived extends Base {}\n" + Methods);
        var ownOnly = Compile("class Derived { valueOf: any = () => 1; }\n" + Methods);
        using var stream = new MemoryStream();
        var modules = new[] { legacy, slots, length, both, ownOnly, legacy };
        int[] versions = [2, 9, 20, 20, 9, 2]; // RT-87: an inherited accessor adds a lineage table
        var ends = new List<long>();
        for (int i = 0; i < modules.Length; i++)
        {
            var start = stream.Position;
            BytecodeSerializer.Serialize(stream, modules[i]);
            Assert.Equal(versions[i], BitConverter.ToInt32(stream.ToArray(), (int)start + 4));
            ends.Add(stream.Position);
        }

        stream.Position = 0;
        var decoded = new BytecodeModule[modules.Length];
        for (int i = 0; i < modules.Length; i++)
        {
            decoded[i] = BytecodeSerializer.Deserialize(stream);
            Assert.Equal(ends[i], stream.Position);
        }

        // Reader validation only; the prefix is a legitimate v9 frame
        // truncated in the final byte, and nothing rejected is executed.
        var data = stream.ToArray();
        using var truncated = new MemoryStream(data, checked((int)ends[0]), checked((int)(ends[1] - ends[0] - 1)));
        Assert.Throws<BytecodeVerificationException>(() => BytecodeSerializer.Deserialize(truncated));

        var vm = new Vm();
        foreach (int i in new[] { 1, 3, 4 })
        {
            var obj = Assert.IsType<TsObjectValue>(vm.Execute(decoded[i], "make"));
            Assert.Equal(9, Int(vm.Execute(decoded[i], "take", [obj])));
            Assert.Equal(7, Int(vm.Execute(modules[i], "take", [obj])));
            Assert.Equal(7, Int(vm.Execute(decoded[i], "take", [new TsObjectValue(new TsObject("Derived"))])));
        }
        foreach (int i in new[] { 2, 3 })
        {
            var obj = Assert.IsType<TsObjectValue>(vm.Execute(decoded[i], "make"));
            Assert.Equal(new byte[] { 0, 0 }, Assert.IsType<TsUint8ArrayValue>(vm.Execute(decoded[i], "acquire", [obj])).Value);
        }
    }

    [Fact]
    public void ContextualArrayJoinHonorsScratchLimitsAndReleasesReservations()
    {
        var module = Compile("class Base { valueOf(): number { return 1; } } class Derived extends Base {}\n" + Methods);
        var inner = new TsArray(1);
        inner.Add(TsValue.FromInt32(1));
        var small = new TsArrayValue(inner);
        var deep = small;
        for (int i = 0; i < 32; i++)
        {
            var layer = new TsArray(1);
            layer.Add(deep);
            deep = new TsArrayValue(layer);
        }
        var vm = new Vm();
        using var ctx = new Context(new VMRuntimeLimits { MaximumMemoryBytes = 460 }, new TsHeap(4096));
        Assert.Contains("ingestion scratch", Assert.Throws<InvalidOperationException>(() =>
            vm.Execute(module, "take", [deep], ctx)).Message);
        Assert.Equal(9, Int(vm.Execute(module, "take", [small], ctx)));
        var limited = new Vm(new VMRuntimeLimits { MaximumInstructions = 45 });
        Assert.Contains("Execution limit", Assert.Throws<InvalidOperationException>(() =>
            limited.Execute(module, "take", [deep])).Message);
        Assert.Equal(9, Int(limited.Execute(module, "take", [small])));
    }

    private static int Int(TsValue? v) => Assert.IsType<TsInt32Value>(v).Value;
}
