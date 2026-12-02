using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-55 stage 1: a store through null or undefined is a catchable script TypeError (V8 wording).
// Before, `undefined.x = 1` was a silent no-op and `null.x = 1` an uncatchable host InvalidOperationException.
// Reads of null/undefined members (stage 3) and delete/calls (stage 2) are unchanged.
public sealed class NullishStoreTests
{
    private static Task<string> Text(string body) => Rt08Harness.Run<string>("export function main(): string { " + body + " }");

    private static async Task<TypeSharpScriptException> Thrown(string body) =>
        await Assert.ThrowsAsync<TypeSharpScriptException>(() => Rt08Harness.Run<double>("export function main(): number { " + body + " }"));

    [Fact]
    public async Task FieldStoreOnUndefinedIsACatchableTypeError() =>
        Assert.Equal("TypeError:Cannot set properties of undefined (setting 'x')", await Text("""
            const o: any = undefined;
            try { o.x = 1; return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));

    [Fact]
    public async Task FieldStoreOnNullIsNowCatchable() =>
        Assert.Equal("TypeError:Cannot set properties of null (setting 'x')", await Text("""
            const o: any = null;
            try { o.x = 1; return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));

    [Fact]
    public async Task ElementStoreOnNullishIsACatchableTypeError()
    {
        Assert.Equal("TypeError:Cannot set properties of null (setting 'k')", await Text("""
            const o: any = null; const k = "k";
            try { o[k] = 1; return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));
        Assert.Equal("TypeError:Cannot set properties of undefined (setting '0')", await Text("""
            const o: any = undefined;
            try { o[0] = 1; return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));
    }

    [Fact]
    public async Task CompoundAndIncrementOnNullishThrow()
    {
        Assert.Equal("TypeError", await Text("""
            const o: any = undefined;
            try { o.x += 1; return "no"; } catch (e: any) { return e.name; }
            """));
        Assert.Equal("TypeError", await Text("""
            const o: any = null;
            try { o.x++; return "no"; } catch (e: any) { return e.name; }
            """));
    }

    [Fact]
    public async Task WriteThroughMissingAnyPropertyThrows() =>
        Assert.Equal("TypeError:Cannot set properties of undefined (setting 'y')", await Text("""
            const o: any = { a: 1 };
            try { o.missing.y = 1; return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));

    [Fact]
    public async Task NullIndexReadIsACatchableTypeError() =>
        Assert.Equal("TypeError:Cannot read properties of null (reading 'x')", await Text("""
            const o: any = null; const k = "x";
            try { const v = o[k]; return "no"; } catch (e: any) { return e.name + ":" + e.message; }
            """));

    [Fact]
    public async Task UncaughtStoreSurfacesAsScriptExceptionToTheHost()
    {
        var ex = await Thrown("const o: any = null; o.x = 1; return 1;");
        Assert.Equal("TypeError", ex.ScriptClassName);
        Assert.Contains("Cannot set properties of null (setting 'x')", ex.Message, StringComparison.Ordinal);
        ex = await Thrown("const n: Record<string, Record<string, number>> = {}; n[\"q\"][\"w\"] = 1; return 1;");
        Assert.Equal("TypeError", ex.ScriptClassName);
        Assert.Contains("Cannot set properties of undefined (setting 'w')", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OptionalChainsAndNullishReadsStayQuiet() =>
        Assert.Equal(5, await Rt08Harness.Run<double>("""
            export function main(): number {
                const n: any = undefined;
                const a = n?.a?.b;
                return (a ?? 5) + (n.x === null || n.x === undefined ? 0 : 1);
            }
            """));

    [Fact]
    public async Task StoresOnRealObjectsAndJsonRoundTripAreUnaffected() =>
        Assert.Equal("{\"a\":{\"b\":2},\"c\":[1,3]}", await Text("""
            const o: any = JSON.parse("{\"a\":{},\"c\":[1,2]}");
            o.a.b = 2; o["c"][1] = 3;
            return JSON.stringify(JSON.parse(JSON.stringify(o)));
            """));
}
