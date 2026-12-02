using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-12b: the builtin Error family as typed classes. `name`, `stack` and an absent `message` are read
// through a fallback (never stored); `message` and `cause` are own but non-enumerable.
public sealed class ErrorMembersTests
{
    private static Task<string> Run(string source) => RunAsync(("app.ts", source));

    [Fact]
    public async Task BuiltinErrorExposesMessageNameAndStack()
    {
        Assert.Equal("boom|Error|Error: boom|Error: boom|Error: boom", await Run("""
            export function run(): string {
                const e = new Error("boom");
                return e.message + "|" + e.name + "|" + e.stack + "|" + String(e) + "|" + `${e}`;
            }
            """));
    }

    [Fact]
    public async Task EveryBuiltinSubclassReportsItsOwnNameAndDerivesFromError()
    {
        Assert.Equal("TypeError:true|RangeError:true|SyntaxError:true|URIError:true|EvalError:true|ReferenceError:true", await Run("""
            export function run(): string {
                const all: Error[] = [new TypeError("a"), new RangeError("b"), new SyntaxError("c"), new URIError("d"), new EvalError("e"), new ReferenceError("f")];
                let out = "";
                for (const e of all) out += (out == "" ? "" : "|") + e.name + ":" + (e instanceof Error);
                return out;
            }
            """));
    }

    [Fact]
    public async Task NameIsTheNearestBuiltinAncestorNotTheUserClassName()
    {
        Assert.Equal("Error|Error|RangeError|Error", await Run("""
            class Failure extends Error { constructor(public code: number) { super("f"); } }
            class NotFound extends Failure {}
            class Bad extends RangeError { constructor() { super("bad"); } }
            export function run(): string {
                const any1: any = new NotFound(1);
                return new Failure(1).name + "|" + new NotFound(2).name + "|" + new Bad().name + "|" + any1.name;
            }
            """));
    }

    [Fact]
    public async Task NameAndMessageFallbackAlsoWorkOnAnyReceivers()
    {
        Assert.Equal("Error/seven/Error: seven", await Run("""
            class Failure extends Error { constructor(public code: number, msg: string) { super(msg); } }
            function describe(e: any): string { return e.name + "/" + e.message + "/" + e.stack; }
            export function run(): string { return describe(new Failure(7, "seven")); }
            """));
    }

    [Fact]
    public async Task AssigningNameCreatesAnEnumerableOwnField()
    {
        Assert.Equal("Custom|Custom: z|name|{\"name\":\"Custom\"}", await Run("""
            class Named extends Error { constructor(m: string) { super(m); this.name = "Custom"; } }
            export function run(): string {
                const a = new Named("z");
                return a.name + "|" + String(a) + "|" + Object.keys(a).join(",") + "|" + JSON.stringify(a);
            }
            """));
    }

    [Fact]
    public async Task SuperWithoutMessageGivesEmptyMessageAndCoercesOthers()
    {
        Assert.Equal("[]|[42]|[]|[true]|Error|Error: x", await Run("""
            class A extends Error { constructor() { super(); } }
            class B extends Error { constructor() { super(42); } }
            class C extends Error { constructor(m?: string) { super(m); } }
            class D extends Error { constructor() { super(true); } }
            export function run(): string {
                return "[" + new A().message + "]|[" + new B().message + "]|[" + new C().message + "]|[" + new D().message + "]|" +
                    String(new A()) + "|" + String(new C("x"));
            }
            """));
    }

    [Fact]
    public async Task CauseIsReadableButNotEnumerable()
    {
        Assert.Equal("c|undefined|inner|[]|{}", await Run("""
            class Failure extends Error { constructor(m: string, opts: any) { super(m, opts); } }
            export function run(): string {
                const withCause = new Error("x", { cause: "c" });
                const plain = new Error("x");
                const nested = new Failure("o", { cause: new Error("inner") });
                return String(withCause.cause) + "|" + String(plain.cause) + "|" + (nested.cause as any).message + "|" +
                    JSON.stringify(Object.keys(withCause)) + "|" + JSON.stringify(withCause);
            }
            """));
    }

    [Fact]
    public async Task MessageAndCauseStayOutOfEveryEnumerationButSubclassFieldsStayIn()
    {
        Assert.Equal("code,tag|1,t|code=1;tag=t;|{\"code\":1,\"tag\":\"t\"}|code,tag|{\"code\":1,\"tag\":\"t\"}|code,tag", await Run("""
            class Failure extends Error {
                tag = "t";
                constructor(public code: number, msg: string) { super(msg, { cause: "c" }); }
            }
            export function run(): string {
                const f = new Failure(1, "m");
                let pairs = "";
                for (const [k, v] of Object.entries(f)) pairs += k + "=" + v + ";";
                const copy = { ...f };
                let keys = "";
                for (const k in f) keys += (keys == "" ? "" : ",") + k;
                return Object.keys(f).join(",") + "|" + Object.values(f).join(",") + "|" + pairs + "|" + JSON.stringify(f) + "|" +
                    keys + "|" + JSON.stringify(Object.assign({}, f)) + "|" + Object.keys(copy).join(",");
            }
            """));
    }

    [Fact]
    public async Task StackIsAReadThroughStringNeverStored()
    {
        Assert.Equal("Error: m|false|Error|Error", await Run("""
            export function run(): string {
                const e = new Error("m");
                const keys = Object.keys(e);
                return e.stack + "|" + keys.includes("stack") + "|" + String(new Error("")) + "|" + new Error().stack;
            }
            """));
    }

    [Fact]
    public async Task ToStringFormatIsNameColonMessage()
    {
        Assert.Equal("Error: m|Error|TypeError: t|Custom", await Run("""
            class Named extends Error { constructor() { super(""); this.name = "Custom"; } }
            export function run(): string {
                return String(new Error("m")) + "|" + String(new Error("")) + "|" + `${new TypeError("t")}` + "|" + String(new Named());
            }
            """));
    }

    [Fact]
    public async Task ThrownNonErrorsKeepTheirValueAndAreNotErrors()
    {
        Assert.Equal("str:false:undefined|42:false|5:false|null:false", await Run("""
            export function run(): string {
                let out = "";
                try { throw "str"; } catch (e) { out += e + ":" + String(e instanceof Error) + ":" + String(e.message); }
                try { throw 42; } catch (e) { out += "|" + e + ":" + String(e instanceof Error); }
                try { throw { code: 5 }; } catch (e) { out += "|" + e.code + ":" + String(e instanceof Error); }
                try { throw null; } catch (e) { out += "|" + e + ":" + String(e instanceof Error); }
                return out;
            }
            """));
    }

    [Fact]
    public async Task SetPrototypeOfIdiomInAnErrorConstructorIsANoOp()
    {
        Assert.Equal("hi|true|Error", await Run("""
            class A extends Error {
                constructor(m: string) { super(m); Object.setPrototypeOf(this, A.prototype); }
            }
            export function run(): string {
                try { throw new A("hi"); } catch (e: any) { return e.message + "|" + String(e instanceof A) + "|" + e.name; }
            }
            """));
        var elsewhere = await BuildErrorAsync(("app.ts", "export function run(): number { const o = {}; Object.setPrototypeOf(o, o); return 1; }"));
        Assert.Contains("setPrototypeOf", elsewhere);
    }

    [Fact]
    public async Task PlainCatchVariableIsAnyButUnknownNeedsNarrowing()
    {
        Assert.Equal("7:seven", await Run("""
            class Failure extends Error { constructor(public code: number, msg: string) { super(msg); } }
            export function run(): string { try { throw new Failure(7, "seven"); } catch (e) { return e.code + ":" + e.message; } }
            """));
        var unknown = await BuildErrorAsync(("app.ts", """
            export function run(): string { try { throw new Error("e"); } catch (e: unknown) { return e.message; } }
            """));
        Assert.Contains("No member 'message' on type 'unknown'", unknown);
    }

    [Fact]
    public async Task VmRaisedErrorsShareTheFamily()
    {
        Assert.Equal("true,true,false,RangeError", await Run("""
            export function run(): string {
                try { new Array(-1); }
                catch (e) { return (e instanceof RangeError) + "," + (e instanceof Error) + "," + (e instanceof TypeError) + "," + e.name; }
                return "none";
            }
            """));
        Assert.Equal("true,true,SyntaxError", await Run("""
            export function run(): string {
                try { JSON.parse("{"); }
                catch (e) { return (e instanceof SyntaxError) + "," + (e instanceof Error) + "," + e.name; }
                return "none";
            }
            """));
    }

    [Fact]
    public async Task ErrorConstructorTakesAtMostMessageAndOptions()
    {
        var tooMany = await BuildErrorAsync(("app.ts", "export function run(): number { const e = new Error(\"a\", {}, 3); return 1; }"));
        Assert.NotNull(tooMany);
    }
}
