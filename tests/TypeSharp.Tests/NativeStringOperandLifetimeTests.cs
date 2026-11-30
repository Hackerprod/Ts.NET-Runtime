using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Vm = TypeSharp.VM.Interpreter.Interpreter;
using Parser = TypeSharp.Syntax.Parser.Parser;

namespace TypeSharp.Tests;

public sealed class NativeStringOperandLifetimeTests
{
    [Fact]
    public void LiveAllocationAndCallableProofsHaveIndependentOrigins()
    {
        const string source = """
            class Root { valueOf(): number { return 1; } }
            class Leaf extends Root {}
            function owned() { return 1; }
            export function literal(): any { return {valueOf: owned}; }
            export function inherited(): any { return new Leaf(); }
            export function hookless(): any { return {}; }
            export function byNumber(o: any) { return "AB".charAt(o); }
            export function rootValue() { return String; }
            export function byAlias(S: any, o: any) { return S(o); }
            """;
        var image = Compile(source);
        var separate = Compile(source);
        var vm = new Vm();
        using var context = vm.CreateContext();
        using var foreign = vm.CreateContext();
        var owned = Assert.IsType<TsObjectValue>(vm.Execute(image, "literal", context: context));
        var derived = Assert.IsType<TsObjectValue>(vm.Execute(image, "inherited", context: context));
        foreach (var value in new[] { owned, derived })
        {
            Assert.Equal("B", Run(image, context, value));
            Assert.Equal("A", Run(image, foreign, value));
            Assert.Equal("A", Run(separate, context, value));
        }
        var real = Assert.IsType<TsFunctionValue>(owned.Value.GetField("valueOf"));
        var hostObject = new TsObject("Object");
        hostObject.SetField("valueOf", real);
        Assert.Equal("A", Run(image, context, TsValue.FromObject(hostObject)));

        var foreignObject = Assert.IsType<TsObjectValue>(vm.Execute(image, "literal", context: foreign));
        var anotherImageObject = Assert.IsType<TsObjectValue>(vm.Execute(separate, "literal", context: context));
        foreach (var rejected in new[] { new TsFunctionValue(real.FunctionName),
            foreignObject.Value.GetField("valueOf"), anotherImageObject.Value.GetField("valueOf") })
        {
            owned.Value.SetField("valueOf", rejected);
            Assert.Equal("A", Run(image, context, owned));
        }
        owned.Value.SetField("toString", real);
        Assert.Equal("1", Text(vm.Execute(image, "byAlias", [NativeString.Root, owned], context)));
        Assert.Equal("[object Object]", Text(vm.Execute(image, "byAlias",
            [new TsFunctionValue("String"), owned], context)));
        Assert.Same(NativeString.Root, vm.Execute(image, "rootValue", context: context));

        context.Dispose();
        Assert.Equal("A", Run(image, foreign, derived));
        Assert.Equal(0, foreign.PendingNativeStringBytes);

        string Run(BytecodeModule image, TypeSharp.VM.Interpreter.ExecutionContext ctx, TsValue o) =>
            Text(vm.Execute(image, "byNumber", [o], ctx));
    }

    [Fact]
    public void NestedOwnClosuresReleaseBothLedgersOnExactScriptThrowAndHostLimit()
    {
        var image = Compile("""
            const sentinel: any = {id: 17};
            export function fail() {
                const inner: any = {valueOf:()=>{throw sentinel;}};
                const outer: any = {valueOf:()=>String.fromCharCode(65, inner).length};
                try { String.fromCodePoint(65, outer); } catch (e: any) { return e === sentinel; }
                return false;
            }
            export function tooBig() {
                const inner: any = {toString:()=>"ZZ"};
                const outer: any = {toString:()=>"X".repeat(8192).concat(inner)};
                return "P".concat(outer);
            }
            export function modest() {
                const inner: any = {toString:()=>"Z"};
                const outer: any = {toString:()=>"Y".concat(inner)};
                return "X".concat(outer);
            }
            export function healthy() { return String.fromCharCode(90); }
            """);
        var vm = new Vm(new VMRuntimeLimits { MaximumMemoryBytes = 4200 });
        using var context = vm.CreateContext();
        Assert.True(Assert.IsType<TsBoolValue>(vm.Execute(image, "fail", context: context)).Value);
        Assert.Equal(0, context.PendingNativeStringBytes);
        Assert.Equal("XYZ", Text(vm.Execute(image, "modest", context: context)));
        Assert.Equal(0, context.PendingNativeStringBytes);
        var error = Assert.Throws<InvalidOperationException>(() => vm.Execute(image, "tooBig", context: context));
        Assert.Contains("Memory limit exceeded", error.Message);
        Assert.Equal(0, context.PendingNativeStringBytes);
        Assert.Empty(context.CallStack);
        Assert.Equal("Z", Text(vm.Execute(image, "healthy", context: context)));
    }

    [Fact]
    public void CancellationInsideTheSecondConversionUnwindsBothDeltas()
    {
        var image = Compile("""
            export function cancelled(wait: any) {
                const inner: any = {toString:()=>wait()};
                const outer: any = {toString:()=>"I".concat(inner)};
                return "O".concat(outer);
            }
            export function healthy() { return String.fromCharCode(90); }
            """);
        var vm = new Vm(new VMRuntimeLimits { ExecutionTimeout = TimeSpan.FromSeconds(2) });
        using var context = vm.CreateContext();
        long observed = 0;
        vm.RegisterHostFunction("waitForCancellation", (_, _) =>
        {
            observed = context.PendingNativeStringBytes;
            Assert.True(context.CancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(8)));
            context.CheckCancellation();
            return TsValue.FromString("unreachable");
        });
        Assert.ThrowsAny<OperationCanceledException>(() =>
            vm.Execute(image, "cancelled", [new TsFunctionValue("waitForCancellation")], context));
        Assert.True(observed >= 512, $"Expected two active String scopes, observed {observed} bytes.");
        Assert.Equal(0, context.PendingNativeStringBytes);
        Assert.Empty(context.CallStack);
        using var fresh = vm.CreateContext();
        Assert.Equal("Z", Text(vm.Execute(image, "healthy", context: fresh)));
    }

    private static string Text(TsValue? value) => Assert.IsType<TsStringValue>(value).Value;

    private static BytecodeModule Compile(string source)
    {
        var parser = new Parser(new Lexer(source).Tokenize());
        var binder = new Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var module = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(module);
        return module;
    }
}
