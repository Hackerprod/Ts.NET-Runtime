using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-55 stage 2: delete on null/undefined and calls through null/undefined are catchable script TypeErrors.
// Before, a call on a nullish receiver escaped as a host InvalidOperationException ("Function 'f' not found for receiver ...")
// and delete was a silent no-op. Member READS (stage 3) are unchanged.
public sealed class NullishCallTests
{
    private static Task<string> Text(string body) => Rt08Harness.Run<string>("export function main(): string { " + body + " }");

    private static async Task<TypeSharpScriptException> Thrown(string body) =>
        await Assert.ThrowsAsync<TypeSharpScriptException>(() => Rt08Harness.Run<double>("export function main(): number { " + body + " }"));

    [Fact]
    public async Task MethodCallOnUndefinedIsACatchableTypeError() =>
        Assert.Equal("TypeError:Cannot read properties of undefined (reading 'm')", await Text("""
            const o: any = undefined;
            try { o.m(); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));

    [Fact]
    public async Task MethodCallOnNullIsACatchableTypeError() =>
        Assert.Equal("TypeError:Cannot read properties of null (reading 'm')", await Text("""
            const o: any = null;
            try { o.m(1, 2); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));

    [Fact]
    public async Task MethodCallOnAbsentMemberReceiverThrows() =>
        Assert.Equal("TypeError:Cannot read properties of undefined (reading 'm')", await Text("""
            const o: any = { a: 1 };
            try { o.missing.m(); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));

    [Fact]
    public async Task UncaughtNullishCallIsATypeSharpScriptException()
    {
        var ex = await Thrown("const o: any = null; o.m(); return 1;");
        Assert.Equal("TypeError", ex.ScriptClassName);
        Assert.Contains("Cannot read properties of null (reading 'm')", ex.Message);
    }

    [Fact]
    public async Task CallingANonFunctionMemberThrows() =>
        Assert.Equal("TypeError:n is not a function", await Text("""
            const o: any = { n: 5 };
            try { o.n(); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));

    [Fact]
    public async Task CallingAnAbsentMemberThrows() =>
        Assert.Equal("TypeError:nope is not a function", await Text("""
            const o: any = { n: 5 };
            try { o.nope(); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));

    [Fact]
    public async Task CallingUndefinedOrNullValueThrows()
    {
        Assert.Equal("TypeError:undefined is not a function", await Text("""
            const f: any = undefined;
            try { f(); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));
        Assert.Equal("TypeError:null is not a function", await Text("""
            const f: any = null;
            try { f(1); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));
        Assert.Equal("TypeError:3 is not a function", await Text("""
            const f: any = 3;
            try { f(); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));
    }

    [Fact]
    public async Task DeleteOnNullishIsACatchableTypeError()
    {
        Assert.Equal("TypeError:Cannot convert undefined or null to object", await Text("""
            const o: any = undefined;
            try { delete o.x; return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));
        Assert.Equal("TypeError:Cannot convert undefined or null to object", await Text("""
            const o: any = null; const k = "k";
            try { delete o[k]; return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));
    }

    [Fact]
    public async Task OptionalCallsStayQuiet() =>
        Assert.Equal("ok", await Text("""
            const o: any = undefined; const n: any = null; const p: any = { a: 1 };
            if (o?.m() !== undefined) return "a";
            if (n?.m() !== undefined) return "b";
            if (p.nope?.() !== undefined) return "c";
            if (o?.a.b.c() !== undefined) return "d";
            return "ok";
            """));

    [Fact]
    public async Task OrdinaryCallsAndDeletesAreUnaffected() =>
        Assert.Equal("3|true|undefined|1,2|7", await Text("""
            const o: any = { a: 1, f(x: number) { return x + 2; } };
            const g = (x: number) => x * 7;
            const arr: any = [1, 2];
            const r1: number = o.f(1);
            const r2: any = delete o.a;
            return String(r1) + "|" + (r2 ? "true" : "false") + "|" + (o.a === undefined ? "undefined" : "set") + "|" + arr.join(",") + "|" + g(1);
            """));

    [Fact]
    public async Task DeleteOnAnObjectStillWorks() =>
        Assert.Equal("true:false", await Text("""
            const o: any = { a: 1 };
            const d: any = delete o.a;
            return d + ":" + ("a" in o ? "true" : "false");
            """));

    [Fact]
    public async Task ElementAndCallResultReceiversThrow()
    {
        Assert.Equal("TypeError:Cannot read properties of undefined (reading 'm')", await Text("""
            const a: any = [1];
            try { a[5].m(); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));
        Assert.Equal("TypeError:Cannot read properties of null (reading 'm')", await Text("""
            function fetchNull(): any { return null; }
            try { fetchNull().m(); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));
    }

    [Fact]
    public async Task NotAFunctionMessageNeverLeaksClrTypeNames()
    {
        Assert.Equal("TypeError:[object Object] is not a function", await Text("""
            const f: any = {};
            try { f(); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));
        Assert.Equal("TypeError:[object Array] is not a function", await Text("""
            const f: any = [1];
            try { f(); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));
        Assert.Equal("TypeError:\"str\" is not a function", await Text("""
            const f: any = "str";
            try { f(); return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));
    }

    [Fact]
    public async Task ThrownErrorIsATypeErrorInstance() =>
        Assert.Equal("yes", await Text("""
            const o: any = null;
            try { o.m(); return "no"; } catch (e: any) { return e instanceof TypeError ? "yes" : "other"; }
            """));

    [Fact]
    public async Task DeleteOnAssertedUndefinedThrows() =>
        Assert.Equal("TypeError:Cannot convert undefined or null to object", await Text("""
            const o: { x?: number } | undefined = undefined;
            try { delete o!.x; return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));

    [Fact]
    public async Task CallThroughAbsentMapEntryThrows() =>
        Assert.Equal("TypeError", await Text("""
            const m = new Map<string, () => number>();
            try { m.get("a")!(); return "no"; } catch (e: any) { return e.name; }
            """));

    [Fact]
    public async Task CallThroughAbsentRecordEntryThrows() =>
        Assert.Equal("TypeError", await Text("""
            const r: Record<string, () => number> = {};
            try { r["a"](); return "no"; } catch (e: any) { return e.name; }
            """));

    [Fact]
    public async Task CallOfANullClassFieldCallbackThrows() =>
        Assert.Equal("TypeError", await Text("""
            class H { cb: (() => number) | null = null; run(): number { return this.cb!(); } }
            try { return String(new H().run()); } catch (e: any) { return e.name; }
            """));
}
