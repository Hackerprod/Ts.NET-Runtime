using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using TypeSharp.Hosting;
using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using Xunit;

namespace TypeSharp.Tests;

// RT-29: control flow statements at module top level (if/for/while/do/try/switch/
// for-of/for-in/blocks/labelled, multi-declarator and destructuring declarations)
// used to be bound but dropped by the module initialiser. They now run in source
// order inside it; declarations nested in them are initialiser locals.
public sealed class ModuleTopLevelFlowTests
{
    private sealed class Project : IDisposable
    {
        public string Dir { get; } = Directory.CreateTempSubdirectory("ts-toplevel-flow-").FullName;
        private readonly List<string> _files = new();

        public Project Add(string relativePath, string source)
        {
            var path = Path.Combine(Dir, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, source);
            _files.Add(path);
            return this;
        }

        public TypeSharpRuntimeBuilder Builder(bool reversed = false)
        {
            var builder = new TypeSharpRuntimeBuilder();
            foreach (var file in reversed ? Enumerable.Reverse(_files) : _files)
                builder.AddSourceFile(file);
            return builder;
        }

        public void Dispose() => Directory.Delete(Dir, recursive: true);
    }

    public static IEnumerable<object[]> BothOrders() => new[] { new object[] { false }, new object[] { true } };

    private static async Task<string> RunAsync(Project project, bool reversed = false)
    {
        await using var runtime = await project.Builder(reversed).BuildAsync();
        return await runtime.InvokeAsync<string>("app", "run");
    }

    private static async Task<string> BuildErrorAsync(Project project)
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => project.Builder().BuildAsync());
        return failure.Message;
    }

    // Single module: `source` followed by run() returning String(expression).
    private static async Task<string> EvalAsync(string source, string expression = "x")
    {
        using var p = new Project().Add("app.ts", source + "\nexport function run(): string { return \"\" + (" + expression + "); }\n");
        return await RunAsync(p);
    }

    [Theory]
    [InlineData("export let x = 0;\nif (true) { x = 1; }", "1")]
    [InlineData("export let x = 0;\nif (false) { x = 1; } else { x = 2; }", "2")]
    [InlineData("export let x = 0;\nfor (let i = 1; i <= 3; i++) { x += i; }", "6")]
    [InlineData("export let x = 0;\nlet i = 0;\nwhile (i < 4) { i++; x += i; }\nx -= 4;", "6")]
    [InlineData("export let x = 0;\nlet i = 0;\ndo { i++; x += i; } while (i < 3);\nx += 0;", "6")]
    [InlineData("export let x = 0;\ntry { x = 1; } catch (e) { x = 99; }", "1")]
    [InlineData("export let x = 0;\ntry { throw new Error(\"boom\"); } catch (e) { x = 2; }", "2")]
    [InlineData("export let x = 0;\n{ x = 7; }", "7")]
    [InlineData("export let x = 0;\nswitch (3) { case 1: x = 1; break; case 3: x = 9; break; default: x = 5; }", "9")]
    [InlineData("export let x = 0;\nfor (const n of [1, 2, 3]) { x += n; }", "6")]
    [InlineData("export let x = \"\";\nconst o = { a: 1, b: 2 };\nfor (const k in o) { x += k; }", "ab")]
    [InlineData("export let x = 0;\nouter: for (let i = 0; i < 3; i++) { for (let j = 0; j < 3; j++) { if (j == 1) continue outer; x++; } }", "3")]
    [InlineData("export let x = 0;\nouter: for (let i = 0; i < 3; i++) { for (let j = 0; j < 3; j++) { x++; if (j == 1) break outer; } }", "2")]
    public async Task TopLevelStatementsRun(string source, string expected) =>
        Assert.Equal(expected, await EvalAsync(source));

    [Fact]
    public async Task FinallyRunsAtTopLevel() =>
        Assert.Equal("2|f", await EvalAsync(
            "let log = \"\";\nexport let x = 0;\ntry { x = 1; throw new Error(\"e\"); } catch (e) { x = 2; } finally { log = \"f\"; }",
            "x + \"|\" + log"));

    [Fact]
    public async Task StatementsKeepSourceOrderWithExpressionStatements() =>
        Assert.Equal("abc", await EvalAsync(
            "export let log = \"\";\nlog += \"a\";\nif (true) { log += \"b\"; }\nlog += \"c\";", "log"));

    [Fact]
    public async Task MultiDeclaratorExportedLetInitialisesEveryName() =>
        Assert.Equal("12", await EvalAsync("export let a = 1, b = 2;", "\"\" + a + b"));

    [Fact]
    public async Task TopLevelDestructuringInitialisesNames() =>
        Assert.Equal("12", await EvalAsync("const o = { p: 1, q: 2 };\nconst { p, q } = o;", "\"\" + p + q"));

    [Fact]
    public async Task BlockLocalsShadowWithoutClobberingModuleGlobals() =>
        Assert.Equal("1", await EvalAsync("export let x = 1;\n{ let x = 5; x++; }"));

    [Fact]
    public async Task BlockShadowOfGlobalReadByFunctionKeepsGlobal() =>
        Assert.Equal("1", await EvalAsync("let g = 1;\nfunction rd(): number { return g; }\n{ let g = 9; g++; }", "rd()"));

    [Fact]
    public async Task SiblingBlocksMayReuseANameWithDifferentTypes() =>
        Assert.Equal("1s", await EvalAsync("export let r = \"\";\n{ let x = 1; r += x; }\n{ let x = \"s\"; r += x; }", "r"));

    [Fact]
    public async Task LoopCountersDoNotLeakIntoModuleScope() =>
        Assert.Equal("9", await EvalAsync("export let x = 0;\nfor (let i = 0; i < 3; i++) { x += i; }\nfor (let i = 10; i < 13; i++) { x += i - 10 + 1; }", "x"));

    [Fact]
    public async Task ModuleLetDeclaredAfterABlockWithTheSameNameStaysGlobal() =>
        Assert.Equal("7", await EvalAsync("{ let z = 1; z++; }\nlet z = 7;\nfunction rz(): number { return z; }", "rz()"));

    [Fact]
    public async Task ClosureOverABlockLocalCapturesIt() =>
        Assert.Equal("5", await EvalAsync("export let x = 0;\n{ let k = 5; const f = (): number => k; x = f(); }"));

    [Fact]
    public async Task FunctionReadsAGlobalAssignedInTopLevelLoop() =>
        Assert.Equal("10", await EvalAsync("let total = 0;\nfor (let i = 1; i <= 4; i++) { total += i; }\nfunction read(): number { return total; }", "read()"));

    [Fact]
    public async Task HoistedFunctionIsCallableFromABlock() =>
        Assert.Equal("8", await EvalAsync("export let x = 0;\n{ x = twice(4); }\nfunction twice(n: number): number { return n * 2; }"));

    [Fact]
    public async Task ClassStaticInitialiserSeesGlobalAssignedInIf() =>
        Assert.Equal("4", await EvalAsync("let base = 0;\nif (true) { base = 4; }\nclass K { static v = base; }", "K.v"));

    [Fact]
    public async Task AwaitInTopLevelForLoop() =>
        Assert.Equal("6", await EvalAsync(
            "async function one(n: number): Promise<number> { return n; }\nexport let x = 0;\nfor (let i = 1; i <= 3; i++) { x += await one(i); }"));

    [Fact]
    public async Task AwaitInTopLevelIf() =>
        Assert.Equal("3", await EvalAsync(
            "async function f(): Promise<number> { return 3; }\nexport let x = 0;\nif (true) { x = await f(); }"));

    [Fact]
    public async Task ThrowInsideTryFinallyAtTopLevelIsABuildError()
    {
        using var p = new Project().Add("app.ts", "let n = 0;\ntry { throw new Error(\"x\"); } finally { n = 1; }\nexport function run(): string { return \"\" + n; }\n");
        var message = await Record.ExceptionAsync(async () => await RunAsync(p));
        Assert.NotNull(message);
        Assert.Contains("x", message!.Message);
    }

    // ---- multi-module ----------------------------------------------------

    [Theory, MemberData(nameof(BothOrders))]
    public async Task ImporterSeesValueAssignedByDependencyLoop(bool reversed)
    {
        using var p = new Project()
            .Add("dep.ts", "export let v = 0;\nfor (let i = 1; i <= 7; i++) { v += i; }\nv += 3;")
            .Add("app.ts", "import { v } from \"./dep\";\nexport function run(): string { return \"\" + v; }");
        Assert.Equal("31", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task ImporterSeesValueAssignedByDependencyIfAndSwitch(bool reversed)
    {
        using var p = new Project()
            .Add("dep.ts", "export let v = 0;\nexport let w = 0;\nif (true) { v = 3; }\nswitch (v) { case 3: w = 4; break; default: w = 1; }")
            .Add("app.ts", "import { v, w } from \"./dep\";\nexport function run(): string { return \"\" + v + w; }");
        Assert.Equal("34", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task ImporterBranchesOnImportedBindingSetByDependency(bool reversed)
    {
        using var p = new Project()
            .Add("dep.ts", "export let flag = 0;\nfor (let i = 0; i < 4; i++) { flag++; }")
            .Add("app.ts", "import { flag } from \"./dep\";\nexport let out = 0;\nif (flag == 4) { out = 4; }\nexport function run(): string { return \"\" + out; }");
        Assert.Equal("4", await RunAsync(p, reversed));
    }

    // ---- diagnostics -----------------------------------------------------

    [Fact]
    public async Task TopLevelReturnIsRejected()
    {
        using var p = new Project().Add("app.ts", "export let n = 1;\nreturn;\nexport function run(): string { return \"\" + n; }");
        Assert.Contains("'return' is not allowed at module top level", await BuildErrorAsync(p));
    }

    [Fact]
    public async Task ReturnInsideTopLevelIfIsRejected()
    {
        using var p = new Project().Add("app.ts", "let n = 1;\nif (true) { return; }\nn = 2;\nexport function run(): string { return \"\" + n; }");
        Assert.Contains("'return' is not allowed at module top level", await BuildErrorAsync(p));
    }

    [Fact]
    public async Task ReturnInsideFunctionsAndMethodsInTopLevelBlocksStaysLegal() =>
        Assert.Equal("3", await EvalAsync(
            "export let x = 0;\nif (true) {\n  function f(): number { return 1; }\n  class C { m(): number { return 2; } }\n  const g = (): number => { return 0; };\n  x = f() + new C().m() + g();\n}"));

    [Fact]
    public async Task BreakAndContinueOutsideLoopsAreRejected()
    {
        using var a = new Project().Add("app.ts", "break;\nexport function run(): string { return \"\"; }");
        Assert.Contains("TS2016", await BuildErrorAsync(a));
        using var b = new Project().Add("app.ts", "if (true) { continue; }\nexport function run(): string { return \"\"; }");
        Assert.Contains("TS2016", await BuildErrorAsync(b));
    }

    [Fact]
    public async Task VarDeclarationsRemainUnsupported()
    {
        using var p = new Project().Add("app.ts", "if (true) { var q = 1; }\nexport function run(): string { return \"\"; }");
        await BuildErrorAsync(p);
    }

    // ---- guard: a new bound statement kind must not be dropped silently ----

    [Fact]
    public void EveryBoundStatementOrDeclarationKindIsClassifiedByTheModuleInitialiserFilter()
    {
        var executed = IRGenerator.ModuleInitializerExecutedKinds;
        var excluded = IRGenerator.ModuleInitializerExcludedKinds;
        Assert.Empty(executed.Intersect(excluded));

        var kinds = typeof(BoundNode).Assembly.GetTypes()
            .Where(t => typeof(BoundNode).IsAssignableFrom(t) && !t.IsAbstract &&
                        (t.Name.EndsWith("Statement", StringComparison.Ordinal) ||
                         t.Name.EndsWith("Declaration", StringComparison.Ordinal) ||
                         t == typeof(BoundSourceFile)))
            .ToList();
        Assert.NotEmpty(kinds);
        var unclassified = kinds.Where(t => !executed.Contains(t) && !excluded.Contains(t)).Select(t => t.Name).ToList();
        Assert.True(unclassified.Count == 0,
            "Bound kinds neither executed nor excluded by the module initialiser: " + string.Join(", ", unclassified) +
            ". Add them to IRGenerator.ModuleInitializerExecutedKinds or ModuleInitializerExcludedKinds.");
    }
}
