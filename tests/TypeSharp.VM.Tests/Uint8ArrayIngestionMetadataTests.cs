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

public sealed class Uint8ArrayIngestionMetadataTests
{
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

    private const string Source = """
        class Parent { get length(): number { return 2; } }
        class Child extends Parent {}
        function make(): any { return new Child(); }
        function take(s: any): Uint8Array { return new Uint8Array(s); }
        function text(): string { return String(123); }
        """;

    [Fact]
    public void SerializedImageKeepsExactFrameAndIndependentOrigin()
    {
        var original = Compile(Source);
        var oldFormat = Compile("""function main(): Uint8Array { return new Uint8Array([7]); }""");
        var v7 = Compile("""function main(): string { return String(42); }""");
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, original);
        long second = stream.Position;
        Assert.Equal(20, BitConverter.ToInt32(stream.ToArray(), 4)); // RT-87: a class inherits the accessor
        BytecodeSerializer.Serialize(stream, oldFormat);
        long third = stream.Position;
        Assert.Equal(2, BitConverter.ToInt32(stream.ToArray(), (int)second + 4));
        BytecodeSerializer.Serialize(stream, v7);
        Assert.Equal(7, BitConverter.ToInt32(stream.ToArray(), (int)third + 4));
        stream.Position = 0;
        var decoded = BytecodeSerializer.Deserialize(stream);
        Assert.Equal(second, stream.Position);
        var legacy = BytecodeSerializer.Deserialize(stream);
        Assert.Equal(third, stream.Position);
        var stringImage = BytecodeSerializer.Deserialize(stream);
        Assert.Equal(stream.Length, stream.Position);
        var vm = new Vm();
        var old = Assert.IsType<TsObjectValue>(vm.Execute(original, "make"));
        var current = Assert.IsType<TsObjectValue>(vm.Execute(decoded, "make"));
        Assert.Equal([0, 0], Bytes(vm.Execute(original, "take", [old])));
        Assert.Equal([0, 0], Bytes(vm.Execute(decoded, "take", [current])));
        Assert.Empty(Bytes(vm.Execute(original, "take", [current])));
        Assert.Empty(Bytes(vm.Execute(decoded, "take", [old])));
        Assert.Equal("123", Assert.IsType<TsStringValue>(vm.Execute(decoded, "text")).Value);
        Assert.Equal([7], Bytes(vm.Execute(legacy, "main")));
        Assert.Equal("42", Assert.IsType<TsStringValue>(vm.Execute(stringImage, "main")).Value);
        using var truncated = new MemoryStream(stream.ToArray(), 0, checked((int)second - 1));
        Assert.Throws<BytecodeVerificationException>(() => BytecodeSerializer.Deserialize(truncated));
    }

    [Fact]
    public void OwnUndefinedAndUnknownHostOriginDoNotInvokeDeclaredGetter()
    {
        var image = Compile(Source);
        var vm = new Vm();
        var current = Assert.IsType<TsObjectValue>(vm.Execute(image, "make"));
        Assert.Equal([0, 0], Bytes(vm.Execute(image, "take", [current])));
        current.Value.SetField("length", TsValue.Void);
        Assert.Empty(Bytes(vm.Execute(image, "take", [current])));
        var host = TsValue.FromObject(new TsObject("Child"));
        Assert.Empty(Bytes(vm.Execute(image, "take", [host])));
    }

    [Fact]
    public void SourceBoundariesStopAtASetterOnlyDescriptorButNotStaticOrPrivateMembers()
    {
        var image = Compile("""
            class Base { get length(): number { return 3; } }
            class Setter extends Base { set length(v: number) {} }
            class Static extends Base { static get length(): number { return 8; } }
            class Private extends Base { get #length(): number { return 9; } }
            function setter(): Uint8Array { return new Uint8Array(new Setter()); }
            function stat(): Uint8Array { return new Uint8Array(new Static()); }
            function priv(): Uint8Array { return new Uint8Array(new Private()); }
            """);
        var vm = new Vm();
        Assert.Empty(Bytes(vm.Execute(image, "setter")));
        Assert.Equal([0, 0, 0], Bytes(vm.Execute(image, "stat")));
        Assert.Equal([0, 0, 0], Bytes(vm.Execute(image, "priv")));
    }

    [Fact]
    public void ScratchIsBoundedByRuntimeAndHeapAndReleasedOnFailure()
    {
        var module = Compile("""
            function take(s: any): Uint8Array { return new Uint8Array(s); }
            """);
        foreach (bool constrainedHeap in new[] { false, true })
        {
            var vm = new Vm();
            var limits = new VMRuntimeLimits { MaximumMemoryBytes = constrainedHeap ? 900 : 256 };
            using var ctx = new Context(limits, new TsHeap(constrainedHeap ? 256 : 900));
            var output = Assert.Throws<InvalidOperationException>(() => vm.Execute(module, "take", [ArrayInput(32)], ctx));
            Assert.Contains("Uint8Array ingestion scratch", output.Message);
            Assert.Equal([7], Bytes(vm.Execute(module, "take", [ArrayInput(1)], ctx)));
        }
    }

    [Fact]
    public void ReentrantConstructionAccountsForStillLiveOuterReservation()
    {
        var module = Compile("""
            function take(s: any): Uint8Array { return new Uint8Array(s); }
            function reenter(s: any): Uint8Array {
                const o:any = {valueOf:()=>new Uint8Array(s)[0]};
                return new Uint8Array([o,1,2,3,4,5,6,7,8,9,10]);
            }
            """);
        var vm = new Vm();
        var limits = new VMRuntimeLimits { MaximumMemoryBytes = 680 };
        using var ctx = new Context(limits, new TsHeap(4096));
        var source = ArrayInput(44);
        Assert.Equal(44, Bytes(vm.Execute(module, "take", [source], ctx)).Length);
        var output = Assert.Throws<InvalidOperationException>(() => vm.Execute(module, "reenter", [source], ctx));
        Assert.Contains("Uint8Array ingestion scratch", output.Message);
        Assert.Equal([7], Bytes(vm.Execute(module, "take", [ArrayInput(1)], ctx)));
    }

    [Fact]
    public void GeneratorResumeChargesLegacyAttemptsAndLoopingFrame()
    {
        var module = Compile("""
            function take(s: any): Uint8Array { return new Uint8Array(s); }
            function* spin(): any { while (true) { } yield 1; }
            function main(): Uint8Array { return new Uint8Array(spin()); }
            """);
        var vm = new Vm(new VMRuntimeLimits { MaximumInstructions = 80 });
        var values = ArrayInput(120);
        var legacy = TsValue.FromGenerator(values.Value);
        Assert.Contains("Execution limit", Assert.Throws<InvalidOperationException>(() => vm.Execute(module, "take", [legacy])).Message);
        Assert.Contains("Execution limit", Assert.Throws<InvalidOperationException>(() => vm.Execute(module, "main")).Message);
        Assert.Equal([7], Bytes(vm.Execute(module, "take", [ArrayInput(1)])));
    }

    private static byte[] Bytes(TsValue? value) => Assert.IsType<TsUint8ArrayValue>(value).Value;

    private static TsArrayValue ArrayInput(int length)
    {
        var array = new TsArray(length);
        for (int i = 0; i < length; ++i) array.Add(TsValue.FromInt32(7));
        return new TsArrayValue(array);
    }
}
