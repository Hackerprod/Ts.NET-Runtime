using TypeSharp.Hosting;
using TypeSharp.VM.Memory;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-12b/c: `export class Failure extends Error` thrown from several modules, hierarchies across
// modules, async, rethrow, finally, and what the host sees.
public sealed class ErrorSubclassCrossModuleTests
{
    private const string Errors = """
        export class Failure extends Error {
            constructor(public code: number, msg: string) { super(msg); }
        }
        export class NotFound extends Failure {}
        """;

    [Fact]
    public async Task ExportedSubclassIsThrownFromSeveralModulesAndCaughtInAnother()
    {
        Assert.Equal("F:1:from a:Error|F:2:from b:Error|NF:3:from c:true", await RunAsync(
            ("errors.ts", Errors),
            ("a.ts", "import { Failure } from \"./errors\"; export function fa(): void { throw new Failure(1, \"from a\"); }"),
            ("b.ts", "import { Failure } from \"./errors\"; export function fb(): void { throw new Failure(2, \"from b\"); }"),
            ("c.ts", "import { NotFound } from \"./errors\"; export function fc(): void { throw new NotFound(3, \"from c\"); }"),
            ("app.ts", """
                import { Failure, NotFound } from "./errors";
                import { fa } from "./a";
                import { fb } from "./b";
                import { fc } from "./c";
                function attempt(f: () => void): string {
                    try { f(); return "none"; }
                    catch (e) {
                        if (e instanceof NotFound) return "NF:" + e.code + ":" + e.message + ":" + String(e instanceof Failure);
                        if (e instanceof Failure) return "F:" + e.code + ":" + e.message + ":" + e.name;
                        return "other";
                    }
                }
                export function run(): string { return attempt(fa) + "|" + attempt(fb) + "|" + attempt(fc); }
                """)));
    }

    [Fact]
    public async Task HierarchyAcrossThreeModulesKeepsFieldsMethodsAndInstanceofOrder()
    {
        Assert.Equal("deep:1:dm:x;failure;notfound;error|notfound-only:2|plain", await RunAsync(
            ("errors.ts", Errors),
            ("deep.ts", """
                import { NotFound } from "./errors";
                export class Deep extends NotFound {
                    extra = "x";
                    describe(): string { return this.code + ":" + this.message; }
                }
                """),
            ("app.ts", """
                import { Failure, NotFound } from "./errors";
                import { Deep } from "./deep";
                function classify(e: any): string {
                    let out = "";
                    if (e instanceof Deep) out += "deep:" + e.describe() + ":" + e.extra + ";";
                    if (e instanceof Failure) out += "failure;";
                    if (e instanceof NotFound) out += "notfound;";
                    if (e instanceof Error) out += "error";
                    return out;
                }
                export function run(): string {
                    let a = ""; let b = ""; let c = "";
                    try { throw new Deep(1, "dm"); } catch (e) { a = classify(e); }
                    try { throw new NotFound(2, "nf"); } catch (e) { b = e instanceof Deep ? "deep" : "notfound-only:" + e.code; }
                    try { throw new Error("e"); } catch (e) { c = e instanceof Failure ? "failure" : "plain"; }
                    return a + "|" + b + "|" + c;
                }
                """)));
    }

    [Fact]
    public async Task ImplicitConstructorForwardsMessageAndParametersUpTheChain()
    {
        Assert.Equal("8:eight|true|9:nine:1|", await RunAsync(
            ("errors.ts", Errors + """

                export class WithField extends Failure { attempts = 1; }
                """),
            ("app.ts", """
                import { NotFound, WithField } from "./errors";
                export function run(): string {
                    const n = new NotFound(8, "eight");
                    const w = new WithField(9, "nine");
                    return n.code + ":" + n.message + "|" + String(n instanceof Error) + "|" + w.code + ":" + w.message + ":" + w.attempts + "|";
                }
                """)));
    }

    [Fact]
    public async Task SubclassShapesParamPropertiesFieldsMethodsGettersStaticsAndSuper()
    {
        Assert.Equal("T4:m:42:from-base:S:true:Error", await RunAsync(
            ("errors.ts", """
                export class Base extends Error {
                    hello(): string { return "from-base"; }
                }
                export class Failure extends Base {
                    static label(): string { return "S"; }
                    public readonly extra: number = 42;
                    constructor(public code: number, msg: string) { super(msg); }
                    get tag(): string { return "T" + this.code; }
                    both(): string { return this.hello(); }
                    static make(): Failure { return new Failure(4, "m"); }
                }
                """),
            ("app.ts", """
                import { Failure } from "./errors";
                export function run(): string {
                    const f = Failure.make();
                    return f.tag + ":" + f.message + ":" + f.extra + ":" + f.both() + ":" + Failure.label() + ":" + String(f instanceof Failure) + ":" + f.name;
                }
                """)));
    }

    [Fact]
    public async Task ConstructorThatThrowsAndAsyncFunctionsShareTheModuleWithTheSubclass()
    {
        Assert.Equal("ctor:bad|async:3|sync:5", await RunAsync(
            ("errors.ts", """
                export class Failure extends Error {
                    constructor(public code: number, msg: string) { super(msg); if (code < 0) throw new RangeError("bad"); }
                }
                export function make(code: number): Failure { return new Failure(code, "m" + code); }
                export async function failLater(code: number): Promise<number> { throw new Failure(code, "later"); }
                export const limit = 10;
                """),
            ("app.ts", """
                import { Failure, make, failLater } from "./errors";
                export async function run(): Promise<string> {
                    let out = "";
                    try { make(-1); } catch (e) { out += "ctor:" + e.message; }
                    try { await failLater(3); } catch (e) { out += "|async:" + (e instanceof Failure ? e.code : -1); }
                    out += "|sync:" + make(5).code;
                    return out;
                }
                """)));
    }

    [Fact]
    public async Task RethrowKeepsIdentityAndFinallyRunsInOrder()
    {
        Assert.Equal("try;fin1;outer;same:true;is:true;|fin2;", await RunAsync(
            ("errors.ts", Errors),
            ("app.ts", """
                import { Failure } from "./errors";
                function thrower(): void { throw new Failure(9, "nine"); }
                export function run(): string {
                    let log = "";
                    try {
                        try { log += "try;"; thrower(); } finally { log += "fin1;"; }
                    } catch (e) {
                        log += "outer;";
                        try { throw e; } catch (e2) { log += "same:" + String(e2 === e) + ";is:" + String(e2 instanceof Failure) + ";"; }
                    }
                    try { log += "|"; } finally { log += "fin2;"; }
                    return log;
                }
                """)));
    }

    [Fact]
    public async Task AsyncRejectionIsCatchableAcrossModulesAndReachesTheHost()
    {
        var files = new[]
        {
            ("errors.ts", Errors),
            ("worker.ts", """
                import { Failure } from "./errors";
                export async function fail(code: number): Promise<number> { throw new Failure(code, "rejected " + code); }
                """),
            ("app.ts", """
                import { Failure } from "./errors";
                import { fail } from "./worker";
                export async function guarded(): Promise<string> {
                    try { await fail(3); return "no"; }
                    catch (e) { return e instanceof Failure ? "caught:" + e.code + ":" + e.message : "other"; }
                }
                export async function unguarded(): Promise<number> { return await fail(4); }
                """)
        };
        await using var runtime = await BuildAsync(files);
        Assert.Equal("caught:3:rejected 3", await runtime.InvokeAsync<string>("app", "guarded"));
        var ex = await Assert.ThrowsAsync<TypeSharpScriptException>(() => runtime.InvokeAsync<int>("app", "unguarded"));
        Assert.Equal("Failure", ex.ScriptClassName);
        Assert.Equal("rejected 4", ex.Message);
        Assert.Equal(4, Convert.ToInt32(ex.Fields["code"]));
    }

    [Fact]
    public async Task ThrownNonErrorValuesPassThroughUntouched()
    {
        Assert.Equal("s:str|n:42|o:o:5|null:null|u:undefined", await RunAsync(
            ("errors.ts", Errors),
            ("app.ts", """
                import { Failure } from "./errors";
                function probe(v: any): string {
                    try { throw v; }
                    catch (e) { return e instanceof Failure ? "failure" : String(e instanceof Error) == "true" ? "error" : (typeof e == "object" && e != null ? "o:" + e.code : String(e)); }
                }
                export function run(): string {
                    return "s:" + probe("str") + "|n:" + probe(42) + "|o:" + probe({ code: 5 }) + "|null:" + probe(null) + "|u:" + probe(undefined);
                }
                """)));
    }

    [Fact]
    public async Task HostSeesTheScriptClassAndItsFieldsForSyncThrows()
    {
        await using var runtime = await BuildAsync(
            ("errors.ts", Errors),
            ("app.ts", """
                import { Failure, NotFound } from "./errors";
                export function boomFailure(): number { throw new Failure(1, "from a"); }
                export function boomNotFound(): number { throw new NotFound(2, "missing"); }
                export function boomRange(): number { throw new RangeError("range"); }
                export function boomString(): number { throw "str"; }
                """));
        var failure = Assert.Throws<TypeSharpScriptException>(() => runtime.Invoke("boomFailure"));
        Assert.IsAssignableFrom<InvalidOperationException>(failure);
        Assert.Equal("Failure", failure.ScriptClassName);
        Assert.Equal("Error", failure.Name);
        Assert.Equal("from a", failure.ScriptMessage);
        Assert.Equal("from a", failure.Message);
        Assert.Equal(1, Convert.ToInt32(failure.Fields["code"]));
        Assert.IsType<TsThrownException>(failure.InnerException);

        var notFound = Assert.Throws<TypeSharpScriptException>(() => runtime.Invoke("boomNotFound"));
        Assert.Equal("NotFound", notFound.ScriptClassName);
        Assert.Equal(2, Convert.ToInt32(notFound.Fields["code"]));

        var range = Assert.Throws<TypeSharpScriptException>(() => runtime.Invoke("boomRange"));
        Assert.Equal("RangeError", range.ScriptClassName);
        Assert.Equal("RangeError", range.Name);

        var text = Assert.Throws<TypeSharpScriptException>(() => runtime.Invoke("boomString"));
        Assert.Equal("str", text.Message);
        Assert.Null(text.ScriptClassName);
    }

    [Fact]
    public async Task AliasedImportsAndReExportsKeepTheSameClassIdentity()
    {
        Assert.Equal("alias:true|reexport:true|ctor:7", await RunAsync(
            ("errors.ts", Errors),
            ("barrel.ts", "export { Failure } from \"./errors\"; export { NotFound as Missing } from \"./errors\";"),
            ("app.ts", """
                import { Failure as F } from "./errors";
                import { Failure as ViaBarrel, Missing } from "./barrel";
                export function run(): string {
                    let out = "";
                    try { throw new F(7, "seven"); } catch (e) { out += "alias:" + String(e instanceof F) + "|reexport:" + String(e instanceof ViaBarrel); }
                    const m = new Missing(1, "m");
                    return out + "|ctor:" + (m instanceof ViaBarrel ? 7 : 0);
                }
                """)));
    }

    [Fact]
    public async Task TheLaneStillOwnsTheNarrowShapeAndKeepsItsPrivateIdentity()
    {
        // A plain `class Notice extends Error { constructor() { super("x") } }` is still GC-15: the
        // private key is the class name at run time; the ordinary neighbour keeps its plain name.
        Assert.Equal("lane:true:mensaje|plain:true:Error", await RunAsync(("app.ts", """
            class Notice extends Error { constructor() { super("mensaje"); } }
            export class Plain extends Error { constructor(public n: number) { super("p"); } }
            export function run(): string {
                const a: any = new Notice();
                const b: any = new Plain(1);
                return "lane:" + String(a instanceof Error) + ":" + a.message + "|plain:" + String(b instanceof Plain) + ":" + b.name;
            }
            """)));
    }

    [Fact]
    public async Task ErrorSubclassWithAnExportedAsyncFunctionInTheSameModuleCompiles()
    {
        Assert.Equal("ok:1", await RunAsync(
            ("errors.ts", """
                export class Failure extends Error { constructor(public code: number) { super("f"); } }
                export async function work(): Promise<number> { return 1; }
                export function code(f: Failure): number { return f.code; }
                """),
            ("app.ts", """
                import { Failure, work, code } from "./errors";
                export async function run(): Promise<string> { return "ok:" + (await work()) + (code(new Failure(0)) == 0 ? "" : "x"); }
                """)));
    }
}
