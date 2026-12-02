using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-55 stage 3b: typed instance calls and typed getters on a null/undefined receiver throw the V8 TypeError
// (CheckReceiver guard), under the same ThrowOnNullishMemberRead option as the reads of stage 3a.
public sealed class NullishReceiverGuardTests
{
    private const string Classes = """
        class C { v: number = 3; m(): number { return 7; } get p(): number { return 1; } me(): C | null { return this; } }
        class Holder { c: C | null = null; items: C[] = []; }
        """;

    private static Task<string> Text(string body, bool strict = true) =>
        Rt08Harness.Run<string>(Classes + " export function main(): string { " + body + " }", strict);

    private static Task<string> Caught(string prelude, string expr, bool strict = true) => Text(
        prelude + " try { return \"ok:\" + String(" + expr + "); } catch (e: any) { return e.name + \":\" + e.message; }", strict);

    [Theory]
    [InlineData("const c: C | null = null;", "c!.m()", "TypeError:Cannot read properties of null (reading 'm')")]
    [InlineData("const c: C | null = null;", "c!.p", "TypeError:Cannot read properties of null (reading 'p')")]
    [InlineData("const o: any = { c: null };", "(o.c as C).m()", "TypeError:Cannot read properties of null (reading 'm')")]
    [InlineData("const o: any = { c: null }; const c = o.c as C;", "c.m()", "TypeError:Cannot read properties of null (reading 'm')")]
    [InlineData("const h = new Holder();", "h.c!.m()", "TypeError:Cannot read properties of null (reading 'm')")]
    [InlineData("const cs: C[] = [new C()];", "cs[2].m()", "TypeError:Cannot read properties of undefined (reading 'm')")]
    [InlineData("const r: Record<string, C> = {};", "r[\"x\"].m()", "TypeError:Cannot read properties of undefined (reading 'm')")]
    [InlineData("const r: Record<string, C> = {};", "r[\"x\"].p", "TypeError:Cannot read properties of undefined (reading 'p')")]
    [InlineData("function f(): C | null { return null; }", "f()!.m()", "TypeError:Cannot read properties of null (reading 'm')")]
    public async Task ClassMethodAndGetterOnNullThrow(string prelude, string expr, string expected) =>
        Assert.Equal(expected, await Caught(prelude, expr));

    [Theory]
    [InlineData("const a: number[] | null = null;", "a!.map((x: number) => x)", "map")]
    [InlineData("const a: number[] | null = null;", "a!.push(1)", "push")]
    [InlineData("const a: number[] | null = null;", "a!.length", "length")]
    [InlineData("const s: string | null = null;", "s!.toUpperCase()", "toUpperCase")]
    [InlineData("const s: string | null = null;", "s!.charCodeAt(0)", "charCodeAt")]
    [InlineData("const m: Map<string, number> | null = null;", "m!.get(\"k\")", "get")]
    [InlineData("const m: Map<string, number> | null = null;", "m!.has(\"k\")", "has")]
    [InlineData("const m: Map<string, number> | null = null;", "m!.size", "size")]
    [InlineData("const s: Set<number> | null = null;", "s!.has(1)", "has")]
    [InlineData("const d: Date | null = null;", "d!.getTime()", "getTime")]
    public async Task BuiltinReceiversThrowTheUniformTypeError(string prelude, string expr, string member) =>
        Assert.Equal($"TypeError:Cannot read properties of null (reading '{member}')", await Caught(prelude, expr));

    [Fact]
    public async Task CastLocalAndStrictTypedLocalAreGuardedToo()
    {
        // JSON null entering typed code through a cast: the declared type says non-null, the value is null.
        Assert.Equal("TypeError:Cannot read properties of null (reading 'toUpperCase')", await Caught(
            "class Cfg { name: string = \"\"; } const k = JSON.parse('{\"name\":null}') as Cfg; const n: string = k.name;", "n.toUpperCase()"));
        Assert.Equal("TypeError:Cannot read properties of null (reading 'length')", await Caught(
            "class Cfg { name: string = \"\"; } const k = JSON.parse('{\"name\":null}') as Cfg; const n: string = k.name;", "n.length"));
        Assert.Equal("TypeError:Cannot read properties of null (reading 'toUpperCase')", await Caught(
            "class Cfg { name: string = \"\"; } const k = JSON.parse('{\"name\":null}') as Cfg;", "k.name.toUpperCase()"));
        Assert.Equal("TypeError:Cannot read properties of null (reading 'm')", await Caught(
            "const o: any = { c: null }; const c = o.c as C;", "c.m()"));
    }

    [Fact]
    public async Task ArgumentsAreNotEvaluatedWhenTheReceiverIsNull()
    {
        const string source = """
            class D { m(x: number): number { return x; } }
            let n = 0;
            function eff(): number { n++; return 1; }
            export function main(): string {
                const d: D | null = null;
                try { d!.m(eff()); return "no"; } catch (e: any) { return e.name + ":" + n; }
            }
            """;
        Assert.Equal("TypeError:0", await Rt08Harness.Run<string>(source));
    }

    [Theory]
    [InlineData("const c: C | null = null;", "c?.m()", "undefined")]
    [InlineData("const c: C | null = null;", "c?.p ?? 4", "4")]
    [InlineData("const c: C | null = null;", "c?.me()!.m()", "undefined")]
    [InlineData("const a: number[] | null = null;", "a?.map((x: number) => x)", "undefined")]
    [InlineData("const s: string | null = null;", "s?.toUpperCase()", "undefined")]
    [InlineData("const o: any = { c: null };", "(o.c as C | null)?.m()", "undefined")]
    [InlineData("const h = new Holder();", "h.c?.m()", "undefined")]
    [InlineData("const c: C | null = new C();", "c!.m()", "7")]
    [InlineData("const c: C | null = new C();", "c!.p", "1")]
    [InlineData("const c = new C();", "c.m() + c.p", "8")]
    public async Task ValidReceiversAndOptionalCallsStayQuiet(string prelude, string expr, string expected)
    {
        Assert.Equal("ok:" + expected, await Caught(prelude, expr));
        Assert.Equal("ok:" + expected, await Caught(prelude, expr, strict: false));
    }

    [Fact]
    public async Task OptionalChainsBehaveLikeJavaScript()
    {
        Assert.Equal("ok:undefined", await Caught("const h = new Holder();", "h.c?.me()!.m()"));
        // `a?.b!.m()`: a null => short-circuits; a.b null => TypeError.
        Assert.Equal("ok:undefined", await Caught("const o: { c: C | null } | null = null;", "o?.c!.m()"));
        Assert.Equal("TypeError:Cannot read properties of null (reading 'm')", await Caught("const o: { c: C | null } | null = { c: null };", "o?.c!.m()"));
    }

    [Fact]
    public async Task LenientOptionRestoresTheOldTypedReceiverBehaviour()
    {
        Assert.Equal("ok:7", await Caught("const c: C | null = null;", "c!.m()", strict: false));
        Assert.Equal("ok:1", await Caught("const c: C | null = null;", "c!.p", strict: false));
    }

    [Fact]
    public async Task UncaughtGuardIsATypeSharpScriptException()
    {
        var error = await Assert.ThrowsAsync<TypeSharpScriptException>(() => Rt08Harness.Run<double>(
            Classes + " export function main(): number { const c: C | null = null; return c!.m(); }"));
        Assert.Equal("TypeError", error.ScriptClassName);
    }

    [Fact]
    public async Task AsyncAndGeneratorBodiesWithGuardsRunAndVerify()
    {
        Assert.Equal("TypeError:Cannot read properties of null (reading 'm')", await Text("""
            function* gen(c: C | null) { yield 1; yield c!.m(); }
            const it = gen(null); it.next();
            try { it.next(); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));
        Assert.Equal("1,7", await Text("""
            function* gen(c: C | null) { yield 1; yield c!.m(); }
            const it = gen(new C()); const a = it.next().value; const b = it.next().value;
            return a + "," + b;
            """));
        Assert.Equal("TypeError:Cannot read properties of null (reading 'm')", await Rt08Harness.Run<string>(Classes + """
            async function f(c: C | null): Promise<number> { return c!.m(); }
            export async function main(): Promise<string> {
                try { await f(null); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            }
            """));
    }

    // ---- IR / image level ----------------------------------------------------------------------------------

    private static BytecodeModule Compile(string source, bool guards = true)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt55s3b-");
        try
        {
            string path = Path.Combine(directory.FullName, "entry.ts");
            File.WriteAllText(path, source);
            var compilation = new TypeScriptCompilation(directory.FullName) { EmitNullishReceiverGuards = guards };
            compilation.AddSourceFile(path);
            var output = compilation.Compile();
            Assert.Empty(compilation.Diagnostics.GetErrors());
            return Assert.Single(output).Value.Bytecode;
        }
        finally { try { directory.Delete(true); } catch { } }
    }

    private static int Guards(BytecodeModule module, string function)
    {
        var code = module.Functions[module.FunctionIndex[function]].Instructions;
        int count = 0;
        for (int at = 0; at < code.Length; at += OpcodeFormats.InstructionSize(code[at]))
            if (code[at] == Opcodes.CheckReceiver) count++;
        return count;
    }

    private static int LeadingVersion(BytecodeModule module)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, module);
        return BitConverter.ToInt32(stream.ToArray(), 4);
    }

    [Fact]
    public void EmissionPolicyGuardsEverythingExceptThisSuperNewLiteralsAndLambdas()
    {
        var module = Compile(Classes + """
            class Base { hi(): number { return 1; } }
            class D extends Base {
                hi(): number { return 2; }
                viaThis(): number { return this.hi(); }
            }
            export function onNew(): number { return new C().m(); }
            export function onLiteral(): number { return [1, 2].map((x: number) => x).length; }
            function make(): C | null { return new C(); }
            export function onCall(): number { return make()!.m(); }
            export function onLocal(c: C): number { return c.m(); }
            export function onCast(o: any): number { return (o as C).m(); }
            export function onGetter(c: C): number { return c.p; }
            export function onOptional(c: C | null): number { return c?.m() ?? 0; }
            export function onStatic(): number { return Math.floor(1.5); }
            """);
        Assert.Equal(0, Guards(module, "D::viaThis"));
        Assert.Equal(0, Guards(module, "onNew"));
        Assert.Equal(0, Guards(module, "onLiteral"));
        Assert.Equal(1, Guards(module, "onCall"));
        Assert.Equal(1, Guards(module, "onLocal"));
        Assert.Equal(1, Guards(module, "onCast"));
        Assert.Equal(1, Guards(module, "onGetter"));
        Assert.Equal(0, Guards(module, "onOptional"));
        Assert.Equal(0, Guards(module, "onStatic"));
        Assert.Equal(21, LeadingVersion(module));
    }

    [Fact]
    public void OffEmitsTheIncumbentBytecodeAndVersion()
    {
        const string source = Classes + "export function main(c: C | null): number { return c!.m() + c!.p; }";
        var off = Compile(source, guards: false);
        Assert.Equal(0, Guards(off, "main"));
        Assert.NotEqual(21, LeadingVersion(off));
        var on = Compile(source, guards: true);
        Assert.Equal(2, Guards(on, "main"));
        Assert.Equal(21, LeadingVersion(on));
        // Identical but for the guards: same functions and, per function, the guard-free stream equals the OFF stream.
        Assert.Equal(off.Functions.Length, on.Functions.Length);
        var onCode = on.Functions[on.FunctionIndex["main"]].Instructions;
        var stripped = new List<byte>();
        for (int at = 0; at < onCode.Length; at += OpcodeFormats.InstructionSize(onCode[at]))
            if (onCode[at] != Opcodes.CheckReceiver)
                stripped.AddRange(onCode.AsSpan(at, OpcodeFormats.InstructionSize(onCode[at])).ToArray());
        Assert.Equal(off.Functions[off.FunctionIndex["main"]].Instructions.Length, stripped.Count);
    }

    [Fact]
    public async Task BuilderOptionDecidesWhetherInstalledModulesCarryGuards()
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt55s3b-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"),
                Classes + " export function main(): string { const c: C | null = null; try { return \"v\" + c!.m(); } catch (e: any) { return e.name; } }");
            await using var strict = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName).BuildAsync();
            await using var lenient = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .ThrowOnNullishMemberRead(false).BuildAsync();
            Assert.Equal("TypeError", strict.Invoke("main")!.ToString());
            Assert.Equal("v7", lenient.Invoke("main")!.ToString());
            Assert.All(strict.ActiveGeneration!.Modules.Values, m => Assert.True(BytecodeVerifier.HasNullishReceiverExtension(m.Bytecode)));
            Assert.All(lenient.ActiveGeneration!.Modules.Values, m => Assert.False(BytecodeVerifier.HasNullishReceiverExtension(m.Bytecode)));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OptionAppliesToHotReloadedGeneration(bool strict)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt55s3b-");
        try
        {
            var source = Path.Combine(directory.FullName, "app.ts");
            string text = Classes + " export function main(): string { const c: C | null = null; const o: any = undefined; try { return \"v\" + c!.m() + o.x; } catch (e: any) { return e.name; } }";
            await File.WriteAllTextAsync(source, text);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(source).ThrowOnNullishMemberRead(strict)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(1)).BuildAsync();
            string expected = strict ? "TypeError" : "v7null";
            Assert.Equal(expected, runtime.Invoke("main")!.ToString());
            var first = runtime.ActiveGeneration!.Id;
            await File.WriteAllTextAsync(source, text + "\n// reloaded");
            Assert.True(await runtime.ReloadAsync(source));
            Assert.NotEqual(first, runtime.ActiveGeneration!.Id);
            Assert.Equal(expected, runtime.Invoke("main")!.ToString());
            Assert.All(runtime.ActiveGeneration.Modules.Values,
                m => Assert.Equal(strict, BytecodeVerifier.HasNullishReceiverExtension(m.Bytecode)));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task LinkedModulesWithGuardsRunAcrossModules()
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt55s3b-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "shapes.ts"),
                "export class Shape { constructor(public id: number) {} area(): number { return this.id; } get twice(): number { return this.id * 2; } }");
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"), """
                import { Shape } from "./shapes";
                export function ok(): number { const s: Shape | null = new Shape(4); return s!.area() + s!.twice; }
                export function bad(): string { const s: Shape | null = null; try { return "v" + s!.area(); } catch (e: any) { return e.message; } }
                """);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName).BuildAsync();
            Assert.Equal("12", runtime.Invoke("ok")!.ToString());
            Assert.Equal("Cannot read properties of null (reading 'area')", runtime.Invoke("bad")!.ToString());
        }
        finally { directory.Delete(recursive: true); }
    }
}
