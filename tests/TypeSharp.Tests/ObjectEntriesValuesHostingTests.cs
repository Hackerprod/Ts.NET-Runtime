using TypeSharp.Hosting;
using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-13-b hosting side: image selection of the object natives across modules and standalone use.
public sealed class ObjectEntriesValuesHostingTests
{
    private static BytecodeModule Compile(string source)
    {
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(source).Tokenize());
        var program = parser.Parse();
        Assert.Empty(parser.Diagnostics);
        var binder = new Binder();
        var bound = binder.Bind(program);
        Assert.False(binder.Diagnostics.HasErrors, string.Join("; ", binder.Diagnostics.All));
        var module = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(module);
        return module;
    }

    [Theory]
    [InlineData("function f(o: any): any { return Object.keys(o); }", true)]
    [InlineData("function f(o: any): any { return Object.values(o); }", true)]
    [InlineData("function f(o: any): any { return Object.entries(o); }", true)]
    [InlineData("function f(o: any): any { const e = Object.entries; return e(o); }", true)]
    [InlineData("function f(o: any): any { return Object.assign({}, o); }", true)]
    [InlineData("function f(o: any): any { return Object.hasOwn(o, \"a\"); }", true)]
    [InlineData("function f(o: any): any { return o.hasOwnProperty(\"a\"); }", true)]
    [InlineData("function f(o: any): any { return Object.fromEntries(o); }", true)]
    [InlineData("function f(o: any): any { return o; }", false)]
    [InlineData("function f(): any { return { label: \"<object-keys>::entries\" }; }", false)]
    public void VerifierSelectsTheObjectNativesOnlyForRealCalls(string source, bool selected)
    {
        Assert.Equal(selected, BytecodeVerifier.VerifyAndSelectObjectKeys(Compile(source)));
    }

    [Fact]
    public void ImagesWithoutTheNativesKeepTheirExactBytecode()
    {
        // No Object.* call: nothing in the image mentions the owner, so ordinary literals stay untracked.
        var module = Compile("function f(): any { const o = { b: 1, a: 2 }; delete o.b; return o; }");
        Assert.DoesNotContain(module.Functions.SelectMany(fn => fn.StringConstants), s => s.StartsWith("<object-keys>"));
    }

    [Fact]
    public void StandaloneCallsRaiseALiveExecutionTypeError()
    {
        foreach (string function in new[] { "keys", "values", "entries", "assign", "hasOwn", "fromEntries" })
        {
            var ex = Assert.Throws<TsThrownException>(() => NativeObjectKeys.StandaloneFor(function)([TsValue.Null]));
            Assert.Equal($"Object.{function} requires a live execution", ex.Message);
        }
    }

    [Fact]
    public async Task HelperModuleUsingEntriesSelectsTheNativesForTheWholeImage()
    {
        var dir = Directory.CreateTempSubdirectory("object-entries-link-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "helper.ts"), """
                export function pairs(o: any): any { return Object.entries(o); }
                export function make(): any { const o: any = { b: 1, 2: "x", a: 2 }; delete o.b; o.b = 5; return o; }
                """);
            File.WriteAllText(Path.Combine(dir.FullName, "entry.ts"), """
                import { pairs, make } from "./helper";
                export function main(): string { return JSON.stringify(pairs(make())); }
                export function direct(): string { return JSON.stringify(Object.values({ k: 1, j: 2 })); }
                export function carry(): any { return make(); }
                export function inspect(o: any): any {
                    try { return JSON.stringify(Object.entries(o)); }
                    catch (e) { const x: any = e; return x.name; }
                }
                """);
            await using var runtime = await new TypeSharpRuntimeBuilder()
                .AddSourceFile(Path.Combine(dir.FullName, "entry.ts"))
                .AddSourceFile(Path.Combine(dir.FullName, "helper.ts")).BuildAsync();
            Assert.Equal("""[["2","x"],["a",2],["b",5]]""", Assert.IsType<TsStringValue>(runtime.Invoke("main")).Value);
            Assert.Equal("[1,2]", Assert.IsType<TsStringValue>(runtime.Invoke("direct")).Value);
            // An object that lost a key in an earlier invocation is not enumerable any more.
            var older = runtime.Invoke("carry")!;
            Assert.Equal("TypeError", Assert.IsType<TsStringValue>(runtime.Invoke("inspect", [older])).Value);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task MemoryLimitsSurfaceAsCatchableRangeErrors()
    {
        var dir = Directory.CreateTempSubdirectory("object-entries-limit-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "app.ts"), """
                export function probe(s: string): any {
                    try { return Object.entries(s); }
                    catch (e) { const x: any = e; return x.name; }
                }
                """);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(Path.Combine(dir.FullName, "app.ts"))
                .ConfigureLimits(limits => limits.MaximumMemoryBytes = 512).BuildAsync();
            Assert.Equal(0, Assert.IsType<TsArrayValue>(runtime.Invoke("probe", [TsValue.FromString("")])).Value.Count);
            Assert.Equal("RangeError", Assert.IsType<TsStringValue>(runtime.Invoke("probe", [TsValue.FromString("Ada😀")])).Value);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
