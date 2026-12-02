using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-55 stage 1: a store through null or undefined is a catchable script TypeError (V8 wording).
// Before, `undefined.x = 1` was a silent no-op and `null.x = 1` an uncatchable host InvalidOperationException.
// Reads of null/undefined members are stage 3 (NullishReadTests); delete/calls are stage 2.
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
    public async Task OptionalChainsStayQuiet() =>
        Assert.Equal(5, await Rt08Harness.Run<double>("""
            export function main(): number {
                const n: any = undefined;
                const a = n?.a?.b;
                return a ?? 5;
            }
            """));

    // RT-55 stage 3 moved the read of `n.x` on undefined from "quiet null" to a TypeError (see NullishReadTests);
    // the lenient option keeps the old behaviour.
    [Fact]
    public async Task NullishReadStaysQuietWithTheLenientOption() =>
        Assert.Equal(0, await Rt08Harness.Run<double>("""
            export function main(): number {
                const n: any = undefined;
                return n.x === null || n.x === undefined ? 0 : 1;
            }
            """, throwOnNullishMemberRead: false));

    [Fact]
    public async Task StoresOnRealObjectsAndJsonRoundTripAreUnaffected() =>
        Assert.Equal("{\"a\":{\"b\":2},\"c\":[1,3]}", await Text("""
            const o: any = JSON.parse("{\"a\":{},\"c\":[1,2]}");
            o.a.b = 2; o["c"][1] = 3;
            return JSON.stringify(JSON.parse(JSON.stringify(o)));
            """));

    [Fact]
    public async Task LogicalAssignmentsOnANullishReceiverThrow()
    {
        foreach (var op in new[] { "??=", "||=", "&&=" })
        {
            var recv = op == "&&=" ? "undefined" : "null";
            Assert.Equal("TypeError", await Text("const o: any = " + recv + "; try { o.x " + op + " 1; return \"no\"; } catch (e: any) { return e.name; }"));
        }
    }

    [Fact]
    public async Task LogicalAssignmentOnAValidReceiverStillWorks() =>
        Assert.Equal("1", await Text("""
            const n: Record<string, Record<string, number>> = {};
            n["q"] ??= {};
            n["q"]["w"] ??= 1;
            return "" + n["q"]["w"];
            """));

    [Fact]
    public async Task DestructuringAssignTargetsOnNullishReceiversThrow()
    {
        Assert.Equal("TypeError", await Text("""
            const o: any = undefined;
            try { [o.x] = [1]; return "no"; } catch (e: any) { return e.name; }
            """));
        Assert.Equal("TypeError", await Text("""
            const o: any = undefined;
            try { ({ a: o.x } = { a: 1 }); return "no"; } catch (e: any) { return e.name; }
            """));
    }

    // A method detached from its object runs with an undefined `this`; as in JS strict mode the store throws.
    [Fact]
    public async Task DetachedMethodThisStoreThrows() =>
        Assert.Equal("TypeError", await Text("""
            class C { x = 0; set(): void { this.x = 1; } }
            const c = new C();
            const f = c.set;
            try { f(); return "no"; } catch (e: any) { return e.name; }
            """));

    [Fact]
    public async Task StaticFieldReceiversAreCheckedAndPlainStaticStoresWork() =>
        Assert.Equal("TypeError:5", await Text("""
            class C { static s: any = null; static n: number = 1; }
            C.n += 4;
            try { C.s.x = 1; return "no"; } catch (e: any) { return e.name + ":" + C.n; }
            """));

    [Fact]
    public async Task ValidStoresAreUnaffected() =>
        Assert.Equal("6:3:2:7", await Text("""
            const a: number[] = [1];
            a[5] = 3;
            const u = new Uint8Array(2);
            u[1]++; u[1]++; u[7] = 9;
            const m: any = new Map<string, number>();
            m["k"] = 7;
            return a.length + ":" + a[5] + ":" + u[1] + ":" + m["k"];
            """));
}
