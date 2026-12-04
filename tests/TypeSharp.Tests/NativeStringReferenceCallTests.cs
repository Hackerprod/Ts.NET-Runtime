using System.Text.Json;
using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.IR;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.Semantics.Binder;
using TypeSharp.Semantics.TypeSystem;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class NativeStringReferenceCallTests
{
    [Theory]
    [InlineData("charAt", "2", "\"A\"")]
    [InlineData("charCodeAt", "2", "65")]
    [InlineData("codePointAt", "2", "65")]
    [InlineData("at", "-1", "\"A\"")]
    [InlineData("toUpperCase", "", "\" ZA\"")]
    [InlineData("toLowerCase", "", "\" za\"")]
    [InlineData("trim", "", "\"ZA\"")]
    [InlineData("trimStart", "", "\"ZA\"")]
    [InlineData("trimEnd", "", "\" ZA\"")]
    [InlineData("substring", "1, 2", "\"Z\"")]
    [InlineData("slice", "1, 2", "\"Z\"")]
    [InlineData("repeat", "2", "\" ZA ZA\"")]
    [InlineData("concat", "\"!\", \"?\"", "\" ZA!?\"")]
    [InlineData("includes", "\"A\", 2", "true")]
    [InlineData("startsWith", "\"Z\", 1", "true")]
    [InlineData("endsWith", "\"Z\", 2", "true")]
    [InlineData("indexOf", "\"A\", 1", "2")]
    [InlineData("lastIndexOf", "\"A\", 1", "-1")]
    [InlineData("replace", "\"A\", \"b\"", "\" Zb\"")]
    [InlineData("replaceAll", "\"A\", \"b\"", "\" Zb\"")]
    [InlineData("padStart", "5, \"_\"", "\"__ ZA\"")]
    [InlineData("padEnd", "5, \"_\"", "\" ZA__\"")]
    [InlineData("split", "\"Z\", 2", "[\" \",\"A\"]")]
    public async Task NativeRoutesShareOneReceiverAndArgumentContract(string method, string args, string expected)
    {
        var calls = from receiver in new[] { "inferred", "typed", "erased", "\" ZA\"" }
                    from route in new[] { $".{method}({args})", $"[\"{method}\"]({args})",
                        $"[wide]({args})", $"[exact]({args})", $".{method}(...pack)",
                        $"[\"{method}\"](...pack)", "[wide](...pack)" }
                    select receiver + route;
        using var file = new Source($$"""
            export function main(): any {
                const inferred = " ZA";
                let typed: string = inferred;
                const erased: any = inferred;
                let wide: string = "{{method}}";
                let exact: "{{method}}" = wide as "{{method}}";
                const pack: any[] = [{{args}}];
                return [{{string.Join(", ", calls)}}];
            }
            """);
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(file.Path).BuildAsync();
        var result = Assert.IsType<TsArrayValue>(runtime.Invoke("main"));
        Assert.Equal(28, result.Value.Count);
        for (int i = 0; i < result.Value.Count; ++i)
            Assert.Equal(expected, Show(result.Value.Get(i)));
    }

    [Theory]
    [InlineData("packing.ts", """["A",true,true,"RKPANPsP!","ZAX?!?","AX","ZbX",["Z","X"],"Z","Z",undefined,"a","zax"]""")]
    [InlineData("optional.ts", """["A",undefined,undefined,"A","A","TypeError","TypeError","first2","next3","KPMUKPKPKA",null]""")]
    [InlineData("signed.ts", """["B","B",67,true,["A","B"],"B"]""")]
    public async Task SamePhysicalWitnessRunsThroughHostingAndLinkedCache(string name, string expected)
    {
        string path = System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "NativeStringReferences", name);
        using var extra = new Source("""
            export function second(): string {
                const s = "AB";
                return s["charAt"](...[1]);
            }
            """);
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).AddSourceFile(extra.Path).BuildAsync();
        Assert.Equal(expected, Show(runtime.Invoke("main")));
        Assert.Equal("\"B\"", Show(runtime.Invoke("second")));

        var compilation = new TypeScriptCompilation(System.IO.Path.GetDirectoryName(path)!);
        compilation.AddSourceFile(path);
        compilation.AddSourceFile(extra.Path);
        var compiled = compilation.Compile();
        Assert.False(compilation.Diagnostics.HasErrors, string.Join("\n", compilation.Diagnostics.All));
        Assert.Equal(2, compiled.Count);
        // The packed-only secondary entry requires the old v2 wire format;
        // the inherited-hook witness must additionally retain its R7 tables.
        // `class Child extends Parent` in packing.ts adds the class lineage envelope (v20, RT-97).
        int mainVersion = name == "packing.ts" ? 20 : 2;
        // Erased optional calls include a String-box guard, while still using
        // their original v2 sections and exactly the same observed results.
        bool boxes = name == "optional.ts";
        var modules = compiled.ToDictionary(pair => pair.Key, pair =>
        {
            var module = pair.Value;
            bool isMain = System.IO.Path.GetFileName(module.SourcePath) == name;
            return new TsModule(pair.Key, module.SourcePath,
                Reload(module.Bytecode, isMain ? mainVersion : 2, isMain && boxes), 1);
        });
        var generation = new RuntimeGeneration(1, modules);
        var linked = TypeSharpRuntime.CreateLinkedModule(generation, new HashSet<string>(), new HashSet<string>());
        var vm = new Interpreter();
        foreach (var image in new[] { linked, Reload(linked, mainVersion, boxes) })
        {
            Assert.Equal(expected, Show(vm.Execute(image, "main")));
            Assert.Equal("\"B\"", Show(vm.Execute(image, "second")));
        }
    }

    [Fact]
    public void BoundComputedCallsUseDeclaredReturnsWithoutWideningTheKey()
    {
        var bound = Bind("""
            function point(s: string, k: "codePointAt") { return s[k](1); }
            function at() { return "ab"["at"](1); }
            function code() { return "ab"["charCodeAt"](1); }
            function index(s: string) { return s["indexOf"]("b"); }
            function optional(s: string) { return s["charAt"]?.(1); }
            function wide(s: string, k: string) { return s[k](1); }
            function wideLocal(s: string) { let k: string = "charAt"; return s[k](1); }
            function erased(s: string, k: any) { return s[k](1); }
            function either(s: string, k: "charAt" | "at") { return s[k](1); }
            function unionReceiver(s: "ab" | "cd") { return s["charAt"](1); }
            function lookalike(s: any) { return s["charAt"](1); }
            """);
        AssertUnion("point", TsType.Number);
        AssertUnion("at", TsType.String);
        Assert.Equal(TsType.Number, Call("code").Type);
        Assert.Equal(TsType.Int32, Call("index").Type);
        Assert.Equal(TsType.String, Assert.IsType<TsNullableType>(Call("optional").Type).ElementType);
        foreach (var name in new[] { "wide", "wideLocal", "erased", "either", "unionReceiver", "lookalike" })
            Assert.Equal(TsType.Void, Call(name).Type);

        void AssertUnion(string name, TsType present) =>
            Assert.Equal(new[] { present, TsType.Undefined }, Assert.IsType<TsUnionType>(Call(name).Type).Types);

        BoundCallExpression Call(string name)
        {
            var fn = bound.Members.OfType<BoundFunctionDeclaration>().Single(f => f.Symbol.Name == name);
            var ret = Assert.IsType<BoundReturnStatement>(Assert.IsType<BoundBlockStatement>(fn.Body).Statements.Last());
            var call = Assert.IsType<BoundCallExpression>(ret.Value);
            Assert.IsType<BoundIndexExpression>(call.Callee);
            return call;
        }
    }

    [Theory]
    [InlineData("s[\"charAt\"](1)", "boolean")]
    [InlineData("s[k](1)", "number")]
    public async Task SignedWrongReturnDiagnosesConcreteSource(string call, string type)
    {
        using var file = new Source($$"""
            export function main(): {{type}} {
                const s = "AB";
                const k: "charAt" = "charAt";
                return {{call}};
            }
            """);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new TypeSharpRuntimeBuilder().AddSourceFile(file.Path).BuildAsync());
        Assert.Contains("TS2010", error.Message);
        Assert.Contains("Cannot return 'string'", error.Message);
    }

    [Fact]
    public void IrRetainsLookedUpCallableAndPreservesDirectAndDetachedPaths()
    {
        var ir = new IRGenerator().Generate(Bind("""
            function direct() { return "AB".charAt(1); }
            function detached() { return "AB".charAt; }
            function literalDot() { return "AB".charAt(...[1]); }
            function primitiveDot(s: string) { return s.charAt(...[1]); }
            function literalComputed() { return "AB"["charAt"](...[1]); }
            function primitiveComputed(s: string) { return s["charAt"](...[1]); }
            """));
        Assert.Contains(Instructions("direct"), i => i.Opcode == Opcode.Call &&
            Equals(i.OperandObject, "String::charAt") && i.Operand1 == 2);
        Assert.Contains(Instructions("detached"), i => i.Opcode == Opcode.LoadFunc &&
            Equals(i.OperandObject, "String::charAt"));
        foreach (var (name, lookup) in new[] { ("literalDot", Opcode.LoadField), ("primitiveDot", Opcode.LoadField),
            ("literalComputed", Opcode.LoadElement), ("primitiveComputed", Opcode.LoadElement) })
        {
            var sequence = Instructions(name);
            var loaded = Assert.Single(sequence, i => i.Opcode == lookup);
            var appended = Assert.Single(sequence, i => i.Opcode == Opcode.ArrayAppendSpread);
            var invoked = Assert.Single(sequence, i => i.Opcode == Opcode.Call &&
                Equals(i.OperandObject, "String::<invoke-member-reference>"));
            Assert.True(Array.IndexOf(sequence, loaded) < Array.IndexOf(sequence, appended));
            Assert.True(Array.IndexOf(sequence, appended) < Array.IndexOf(sequence, invoked));
            Assert.Equal(3, invoked.Operand1);
            Assert.DoesNotContain(sequence, i => i.Opcode == Opcode.LoadFunc);
        }

        Instruction[] Instructions(string name) =>
            ir.Functions.Single(f => f.Name == name).Blocks.SelectMany(b => b.Instructions).ToArray();
    }

    private static BoundSourceFile Bind(string source)
    {
        var binder = new Binder();
        var bound = binder.Bind(new Parser(new Lexer(source).Tokenize()).Parse());
        Assert.False(binder.Diagnostics.HasErrors, string.Join("\n", binder.Diagnostics.All));
        return bound;
    }

    private static BytecodeModule Reload(BytecodeModule image, int wireVersion, bool boxes = false)
    {
        using var bytes = new MemoryStream();
        BytecodeSerializer.Serialize(bytes, image);
        using var reader = new BinaryReader(bytes, System.Text.Encoding.UTF8, leaveOpen: true);
        bytes.Position = 4;
        if (boxes) Assert.Equal(10, reader.ReadInt32());
        Assert.Equal(wireVersion, reader.ReadInt32());
        bytes.Position = 0;
        return BytecodeSerializer.Deserialize(bytes);
    }

    private static string Show(TsValue? value) => value switch
    {
        TsArrayValue a => "[" + string.Join(",", Enumerable.Range(0, a.Value.Count).Select(i => Show(a.Value.Get(i)))) + "]",
        TsStringValue s => JsonSerializer.Serialize(s.Value),
        TsBoolValue b => b.Value ? "true" : "false",
        TsVoid => "undefined",
        TsNull => "null",
        _ => value?.ToString() ?? "<null CLR>"
    };

    private sealed class Source : IDisposable
    {
        private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("typestring-reference-");
        public string Path { get; }
        public Source(string source)
        {
            Path = System.IO.Path.Combine(_dir.FullName, "entry.ts");
            File.WriteAllText(Path, source);
        }
        public void Dispose() => _dir.Delete(recursive: true);
    }
}
