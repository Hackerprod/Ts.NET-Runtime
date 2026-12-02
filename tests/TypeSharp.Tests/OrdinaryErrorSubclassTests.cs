using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.Semantics.Binder;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class OrdinaryErrorSubclassTests
{
    private const string Prefix = "\u0001TSNET.GC15/";
    private const string Notice = """class Notice extends Error { constructor() { super("mensaje"); } }""";
    private const string RoundtripSource = """
        class Notice extends Error { constructor() { super("mensaje"); } }
        export function main(): string {
            const notice = new Notice();
            if (notice.message !== "mensaje") return "missing message";
            try { throw notice; }
            catch (caught) { const result: any = caught; return result === notice ? result.message : "identity lost"; }
        }
        """;

    [Fact]
    public void TypedMessageAndCaughtObjectArePreserved()
    {
        Assert.Equal("mensaje", Run(Single(RoundtripSource).Bytecode));
        Assert.Equal("mensaje", Run(Single("""
            export function main(): string { return new Notice().message; }
            class Notice extends Error { constructor() { super(("mensaje")); } }
            """).Bytecode));
    }

    [Fact]
    public void SuperMessagePrecedesInstanceInitializersAndBody()
    {
        var compiled = Single("""
            let order: string = "";
            function mark(s: string): string { order = order + s; return s; }
            function makeText(): string { mark("caller/"); return "text"; }
            function fail(): string { mark("failed/"); throw "argument"; }
            class Notice extends Error {
                first: string = mark(this.message + "/");
                second: string = mark("second/");
                constructor(text: string) { super((text)); mark("body/"); }
            }
            export function main(): string {
                try { new Notice(fail()); } catch (caught) { mark("caught/"); }
                new Notice(makeText());
                return order;
            }
            """);
        Assert.Equal("failed/caught/caller/text/second/body/", Run(compiled.Bytecode));
        var constructor = Assert.Single(compiled.Bytecode.Functions, f => f.Name.StartsWith(Prefix, StringComparison.Ordinal));
        Assert.Equal(2, constructor.ParameterCount); // the incumbent receiver ABI
        var ops = Ops(constructor).ToArray();
        Assert.Equal(new byte[] { Opcodes.LoadThis, Opcodes.LoadArg, Opcodes.StoreField }, ops.Take(3).Select(op => op.Code));
        Assert.Equal("message", ops[2].Operand);
        Assert.Single(ops, op => op is (Opcodes.StoreField, "message"));
        Assert.DoesNotContain(ops, op => op.Code is Opcodes.NewObject or Opcodes.TypeCheck || op.Operand == "Error::.ctor");
    }

    [Fact]
    public void AuthoredErrorAndOrdinarySuperclassRemainManaged()
    {
        const string authored = """
            class Notice : Error { constructor() { super("own!"); } }
            class Error { text: string; constructor(s: string) { this.text = s; } }
            class Plain { x: number; static constructor(n: number) { this.x = n; } }
            class Inherited extends Plain { constructor() { super(7); } }
            class Meter<> {}
            export function main<>(): string {
                const unrelated: readonly Meter = new Meter<>();
                return new Notice().text + new Inherited().x;
            }
            """;
        var oldGrammar = Single(authored).Bytecode;
        Assert.Equal("own!7", Run(oldGrammar));
        Assert.Contains("Error::.ctor", oldGrammar.FunctionIndex.Keys);
        Assert.Contains("Plain::.ctor", oldGrammar.FunctionIndex.Keys);
        Assert.DoesNotContain(oldGrammar.Functions, f => f.Name.StartsWith(Prefix, StringComparison.Ordinal));
        Assert.Equal("mensaje!", Run(Single(Notice + """
            class Other { text: string; constructor() { this.text = "!"; } }
            class Child extends Other { constructor() { super(); } }
            export function main(): string { const a = new Child(); return new Notice().message + a.text; }
            """).Bytecode));
    }

    [Fact]
    public void ShadowedAndUnsupportedFormsDoNotGainIntrinsicSuper()
    {
        const string unexportedDestructure = """
            class Notice extends Error { constructor() { super("message"); } }
            const { caption } = { caption: "label" };
            export function main(): string { return new Notice().message; }
            """ + "\n";
        const string exportedDestructure = """
            class Notice extends Error { constructor() { super("message"); } }
            export const { caption } = { caption: "label" };
            export function main(): string { return new Notice().message; }
            """ + "\n";
        const string exportedSimple = """
            class Notice extends Error { constructor() { super("message"); } }
            export const caption = "label";
            export function main(): string { return new Notice().message; }
            """ + "\n";

        var local = Single(unexportedDestructure).Bytecode;
        var privateConstructor = Assert.Single(local.Functions, f => f.Name.StartsWith(Prefix, StringComparison.Ordinal));
        Assert.Equal(Key("entry") + "::.ctor", privateConstructor.Name);
        CheckAllocation(local, "main", Key("entry"));
        Assert.Equal("message", Run(local));
        Declined(exportedDestructure, "primitive functions");
        Declined(exportedSimple, "primitive functions");

        const string directMain = "export function main(): string { return new Notice().message; }";
        var arrayBinding = Notice + """ export const [caption] = ["label"]; """ + directMain;
        var defaultExpression = Notice + """ export default "caption"; """ + directMain;
        foreach (var source in new[] { arrayBinding, defaultExpression })
        {
            var ordinaryParser = new Parser(new Lexer(source, "entry.ts").Tokenize());
            ordinaryParser.Parse("entry.ts");
            Assert.Empty(ordinaryParser.Diagnostics);
            Declined(source, "primitive functions");
        }

        foreach (var (source, diagnostic) in new (string, string)[]
        {
            (Notice + " const Error = 1;", "shadowed"),
            (Notice + " const { nested: { value: Error } } = { nested: { value: 1 } };", "shadowed"),
            (Notice + " let Error = 1, n = 2;", "shadowed"),
            (Notice + " class Child extends Notice {}", "descendant"),
            ("class Child extends Notice {} " + Notice, "descendant"),
            (Notice + " type Alias = Notice; class Child extends Alias {}", "descendant"),
            (Notice + " const value = new Notice(); class Child extends value {}", "descendant"),
            (Notice + " const child = class extends Notice {};", "descendant"),
            (Notice + " function child(): number { class Child extends Notice {} return 1; }", "descendant"),
            (Notice + " function construct(): number { const child = new Notice(); const n = new child(); return 1; }", "exact direct"),
            (Notice + " type Alias = Notice; function construct(): number { const n = new Alias(); return 1; }", "exact direct"),
            (Notice + " function construct(): number { const n = new Notice<>(); return 1; }", "exact direct"),
            (Notice + " function construct(): number { const n = new (Notice)(); return 1; }", "exact direct"),
            (Notice + " function construct(): number { const n = new readonly Notice(); return 1; }", "exact direct"),
            (Notice + " function construct(): number { const n = new Notice(); const Notice = 1; return 1; }", "exact direct"),
            (Notice + " const Alias = Notice;", "class values"),
            (Notice + " export { Notice as Alias };", "primitive functions"),
            (Notice + " export function emit(): Notice { return new Notice(); }", "primitive functions"),
            (Notice + " export function main<>(): string { return new Notice().message; }", "primitive functions"),
            (Notice + " export function main(): readonly string { return new Notice().message; }", "primitive functions"),
            (Notice + " export function main(a: (readonly string)): string { return a; }", "primitive functions"),
            (Notice + " export async function main(): string { return new Notice().message; }", "primitive functions"),
            (Notice.Replace("Notice extends", "Notice<> extends"), "extends Error header"),
            (Notice.Replace("extends Error", "extends Error<>"), "extends Error header"),
            (Notice.Replace("extends Error", "extends readonly Error"), "extends Error header"),
            (Notice.Replace("extends Error", "extends (readonly Error)"), "extends Error header"),
            (Notice.Replace("extends Error", "extends (Error)"), "extends Error header"),
            (Notice.Replace("extends Error", ": Error"), "extends Error header"),
            ("export " + Notice, "extends Error header"),
            (Notice.Replace("constructor", "static constructor"), "ordinary explicit constructor"),
            (Notice.Replace("constructor", "private constructor"), "ordinary explicit constructor"),
            (Notice.Replace("constructor", "public constructor"), "ordinary explicit constructor"),
            (Notice.Replace("constructor", "@audit constructor"), "ordinary explicit constructor"),
            (Notice.Replace("constructor", "item<>: string; constructor"), "ordinary instance fields"),
            (Notice.Replace("constructor", "public item: string; constructor"), "ordinary instance fields"),
            (Notice.Replace("constructor", "message: string; constructor"), "ordinary instance fields"),
            (Notice.Replace("constructor", "read(): string { return \"x\"; } constructor"), "ordinary instance fields"),
            (Notice.Replace("constructor", "get note(): string { return \"x\"; } constructor"), "ordinary instance fields"),
            (Notice.Replace("constructor()", "constructor(private note: string)"), "ordinary explicit constructor"),
            (Notice.Replace("constructor()", "constructor(note?: string)"), "ordinary explicit constructor"),
            (Notice.Replace("constructor()", "constructor(note: string = \"x\")"), "ordinary explicit constructor"),
            (Notice.Replace("constructor()", "constructor(...note: string[])"), "ordinary explicit constructor"),
            (Notice.Replace("constructor()", "constructor(note: readonly string)"), "ordinary explicit constructor"),
            (Notice.Replace("constructor()", "constructor(note: (readonly string))"), "ordinary explicit constructor"),
            (Notice.Replace("super(", "super<>("), "first direct super"),
            (Notice.Replace("super(", "(super)("), "first direct super"),
            (Notice.Replace("super(\"mensaje\");", "(super(\"mensaje\"));"), "first direct super"),
            (Notice.Replace("super(", "const first = 1; super("), "first direct super"),
            (Notice.Replace("\"mensaje\"", "this.message"), "first direct super"),
            (Notice.Replace("\"mensaje\"", "(() => \"x\")()"), "first direct super"),
            ("const word = \"x\"; " + Notice.Replace("\"mensaje\"", "word"), "exact string parameter"),
            ("class Notice extends Error {}", "ordinary explicit constructor")
        })
            Declined(source, diagnostic);

        Assert.Equal("mensaje", Run(Single(Notice + """
            export function main(): string { { const Error = 1; } return new Notice().message; }
            """).Bytecode));
        var parser = new Parser(new Lexer(RoundtripSource, "raw.ts").Tokenize());
        var bare = new Binder();
        bare.Bind(parser.Parse("raw.ts"));
        Assert.Empty(parser.Diagnostics);
        Assert.Contains(bare.Diagnostics.GetErrors(), d => d.Message.Contains("canonical Hosting source compilation unit", StringComparison.Ordinal));
    }

    [Fact]
    public void PlainAndVmErrorsKeepTheirIncumbentBehavior()
    {
        const string direct = """
            export function main(): string {
                const error: any = new Error("standard message");
                try { throw error; }
                catch (caught) { const same: any = caught; return same === error ? same.message : "identity lost"; }
            }
            """;
        Assert.Equal("standard message", Run(Single(direct).Bytecode));
        const string native = """
            export function main(): string {
                try { const n = new Array(-1); }
                catch (caught) { const e: any = caught; return typeof e.message; }
                return "unexpected";
            }
            """;
        Assert.Equal("string", Run(Single(native).Bytecode));
        // RT-12b: the builtin Error is a real class type now, so its members are readable.
        Assert.Equal("standard message", Run(Single("""export function main(): string { return new Error("standard message").message; }""").Bytecode));
    }

    [Fact]
    public void GenuineStandaloneArtifactRunsInBothReaders()
    {
        var original = Single(RoundtripSource).Bytecode;
        var ctor = Assert.Single(original.Functions, f => f.Name == Key("entry") + "::.ctor");
        Assert.DoesNotContain("Notice::.ctor", original.FunctionIndex.Keys);
        Assert.Equal(new (byte, string?)[] {
            (Opcodes.LoadThis, null), (Opcodes.LoadConstString, "mensaje"), (Opcodes.StoreField, "message")
        }, Ops(ctor).Take(3));
        Assert.Single(Ops(original.Functions[original.FunctionIndex["main"]]), op => op == (Opcodes.NewObject, Key("entry")));
        Assert.Equal("mensaje", ReadColdAndWarm(original));
    }

    [Fact]
    public async Task GenuineLinkedArtifactRunsInBothReaders()
    {
        const string one = """
            class Notice extends Error { constructor() { super("one"); } }
            export function left(): string { return new Notice().message; }
            """;
        const string two = """
            class Notice extends Error { constructor() { super("two"); } }
            export function right(): string { return new Notice().message; }
            """;
        var dir = Directory.CreateTempSubdirectory("ordinary-errors-linked-");
        try
        {
            var root = dir.FullName;
            Write("entry", """
                import { left } from './first';
                import { right } from './second';
                export function main(): string { return left() + "/" + right(); }
                """);
            Write("first", one);
            foreach (var (peer, expected, operand, ordinaryCtor) in new[]
            {
                ("""class Notice {} export function right(): string { const n: any = new Notice(); return typeof n.message === "string" ? n.message : "absent"; }""", "one/absent", "Notice", false),
                ("""class Notice { label: string; constructor() { this.label = "plain"; } } export function right(): string { return new Notice().label; }""", "one/plain", "Notice", true),
                (two, "one/two", Key("second"), false)
            })
            {
                Write("second", peer);
                await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(root).BuildAsync();
                var generation = Assert.IsType<RuntimeGeneration>(runtime.ActiveGeneration);
                var linked = runtime.GetInstalledLinkedModule(generation);
                Assert.Equal(expected, ReadColdAndWarm(linked));
                Assert.Equal(expected, ((TsStringValue)runtime.Invoke("main")!).Value);
                Assert.True(linked.FunctionIndex.ContainsKey(Key("first") + "::.ctor"));
                Assert.Equal(ordinaryCtor, linked.FunctionIndex.ContainsKey("Notice::.ctor"));
                Assert.Equal(operand == "Notice" ? 1 : 2, linked.Functions.Count(f => f.Name.StartsWith(Prefix, StringComparison.Ordinal)));
                CheckAllocation(generation.Modules["first"].Bytecode, "left", Key("first"));
                CheckAllocation(generation.Modules["second"].Bytecode, "right", operand);
                CheckAllocation(linked, "left", Key("first"));
                CheckAllocation(linked, "right", operand);
            }

            await using (var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(root)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync())
            {
                Write("second", two.Replace("\"two\"", "\"new\""));
                Assert.True(await runtime.ReloadAsync(Path.Combine(root, "second.ts")));
                var generation = Assert.IsType<RuntimeGeneration>(runtime.ActiveGeneration);
                CheckAllocation(generation.Modules["second"].Bytecode, "right", Key("second"));
                Assert.Equal("one/new", ((TsStringValue)runtime.Invoke("main")!).Value);
            }
            var first = Single(one);
            var other = Single(two);
            Assert.Equal(first.ModuleId, other.ModuleId);
            var duplicate = new RuntimeGeneration(1, new Dictionary<string, TsModule>
            {
                ["left"] = new("left", Path.Combine(root, "first.ts"), first.Bytecode, 1),
                ["right"] = new("right", Path.Combine(root, "second.ts"), other.Bytecode, 1)
            });
            var names = new HashSet<string>();
            Assert.Contains("Duplicate private Error subclass constructor", Assert.Throws<InvalidOperationException>(() =>
                TypeSharpRuntime.CreateLinkedModule(duplicate, names, names)).Message);

            void Write(string name, string text) => File.WriteAllText(Path.Combine(root, name + ".ts"), text);
        }
        finally { dir.Delete(recursive: true); }
    }

    private static string Key(string moduleId) =>
        Prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(moduleId))).ToLowerInvariant() + "/00000000";

    private static void CheckAllocation(BytecodeModule image, string function, string expected)
    {
        var op = Assert.Single(Ops(image.Functions[image.FunctionIndex[function]]), i => i.Code == Opcodes.NewObject);
        Assert.Equal(expected, op.Operand);
    }

    private static CompiledModule Single(string source)
    {
        var (outputs, diagnostics) = Compile(source);
        Assert.Empty(diagnostics);
        return Assert.Single(outputs).Value;
    }

    private static void Declined(string source, string message, bool feature = true)
    {
        var (outputs, diagnostics) = Compile(source);
        Assert.Empty(outputs);
        Assert.True(diagnostics.Any(d => (!feature || d.Contains("Error subclass: ", StringComparison.Ordinal)) && d.Contains(message, StringComparison.Ordinal)),
            source + Environment.NewLine + string.Join(Environment.NewLine, diagnostics));
    }

    private static (Dictionary<string, CompiledModule>, string[]) Compile(string source)
    {
        var dir = Directory.CreateTempSubdirectory("ordinary-error-");
        try
        {
            string path = Path.Combine(dir.FullName, "entry.ts");
            File.WriteAllText(path, source);
            // These tests pin the GC-15 lane itself: its own diagnostics, not the RT-12b ordinary retry.
            var compiler = new TypeScriptCompilation(dir.FullName) { RetryDeclinedErrorSubclasses = false };
            compiler.AddSourceFile(path);
            var output = compiler.Compile();
            return (output, compiler.Diagnostics.GetErrors().Select(d => d.ToString()).ToArray());
        }
        finally { dir.Delete(recursive: true); }
    }

    private static IEnumerable<(byte Code, string? Operand)> Ops(BytecodeFunction function)
    {
        var code = function.Instructions;
        for (int at = 0; at < code.Length; at += OpcodeFormats.InstructionSize(code[at]))
        {
            byte op = code[at];
            string? operand = op is Opcodes.NewObject or Opcodes.LoadConstString or Opcodes.StoreField or Opcodes.Call
                ? function.StringConstants[BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(at + 1, 4))]
                : null;
            yield return (op, operand);
        }
    }

    private static string Run(BytecodeModule image)
    {
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        foreach (var name in image.FunctionIndex.Keys.Where(n => n.StartsWith("$module_init_", StringComparison.Ordinal)))
            vm.Execute(image, name, context: context);
        return Assert.IsType<TsStringValue>(vm.Execute(image, "main", context: context)).Value;
    }

    private static string ReadColdAndWarm(BytecodeModule original)
    {
        using var bytes = new MemoryStream();
        BytecodeSerializer.Serialize(bytes, original);
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(bytes.GetBuffer().AsSpan(4, 4)));
        bytes.Position = 0;
        var cold = BytecodeSerializer.Deserialize(bytes);
        string value = Run(cold);
        using var next = new MemoryStream();
        BytecodeSerializer.Serialize(next, cold);
        Assert.Equal(bytes.ToArray(), next.ToArray());
        next.Position = 0;
        Assert.Equal(value, Run(BytecodeSerializer.Deserialize(next)));
        return value;
    }
}
