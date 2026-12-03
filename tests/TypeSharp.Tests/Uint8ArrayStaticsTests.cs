using TypeSharp.Hosting;
using Xunit;

namespace TypeSharp.Tests;

// RT-78: `Uint8Array.of` and `Uint8Array.from(source, mapFn?, thisArg?)`. Expected values are node's, except where
// a test says the runtime is more lenient (statics held as values).
public sealed class Uint8ArrayStaticsTests
{
    private const string Join = "function J(u: Uint8Array): string { return Array.from(u).join(\",\"); }\n";

    private static Task<string> Main(string body, string declarations = "") =>
        Rt08Harness.Run<string>(Join + declarations + "\nexport function main(): string { " + body + " }");

    private static Task<string> Caught(string statement) =>
        Main($"try {{ {statement}; }} catch (e: any) {{ return e.name; }} return \"no throw\";");

    [Theory]
    [InlineData("J(Uint8Array.of(1, 2, 300, -1, 1.9))", "1,2,44,255,1")]
    [InlineData("J(Uint8Array.of())", "")]
    [InlineData("J(Uint8Array.of({ valueOf() { return 7; } } as any, '8' as any, true as any, null as any))", "7,8,1,0")]
    [InlineData("J(Uint8Array.from([1, 2, 3]))", "1,2,3")]
    [InlineData("J(Uint8Array.from([1, 2, 300], (v: number, i: number) => v * 2 + i))", "2,5,90")]
    [InlineData("J(Uint8Array.from([1, 2], v => v * 2))", "2,4")]
    [InlineData("J(Uint8Array.from(new Set([4, 5])))", "4,5")]
    [InlineData("J(Uint8Array.from(new Set([4, 5]), (v: any) => v + 1))", "5,6")]
    [InlineData("J(Uint8Array.from(new Uint8Array([7, 8])))", "7,8")]
    [InlineData("J(Uint8Array.from(new Uint8Array([7, 8]), (v: any) => v * 2))", "14,16")]
    [InlineData("J(Uint8Array.from('123' as any))", "1,2,3")]
    [InlineData("J(Uint8Array.from('\\u{1F600}1' as any))", "0,1")]
    [InlineData("J(Uint8Array.from({ length: 2, 0: 5, 1: 6 } as any))", "5,6")]
    [InlineData("J(Uint8Array.from({ length: { valueOf() { return 2; } }, 0: 5, 1: 6 } as any))", "5,6")]
    [InlineData("J(Uint8Array.from({ length: '2', 0: 5, 1: 6 } as any, (v: any) => v + 1))", "6,7")]
    [InlineData("J(Uint8Array.from((function* () { yield 1; yield 2; })() as any))", "1,2")]
    [InlineData("J(Uint8Array.from((function* () { yield 1; yield 2; })() as any, (v: any) => v * 3))", "3,6")]
    [InlineData("J(Uint8Array.from(new Map([[1, 2]]) as any))", "0")]
    [InlineData("J(Uint8Array.from(new Map([[1, 2]]) as any, (p: any) => p[0] + p[1]))", "3")]
    [InlineData("J(Uint8Array.from(5 as any))", "")]
    [InlineData("J(Uint8Array.from([1], undefined))", "1")]
    public async Task StaticsMatchNode(string expression, string expected) =>
        Assert.Equal(expected, await Main($"return {expression};"));

    [Fact]
    public async Task ThisArgReachesTheMapper() =>
        Assert.Equal("11,12", await Main("""
            return J(Uint8Array.from([1, 2], function (v: number) { return v + (this as any).k; }, { k: 10 }));
            """));

    [Fact]
    public async Task FromCopiesInsteadOfSharing() =>
        Assert.Equal("1|9", await Main("""
            const a = new Uint8Array([1, 2]);
            const b = Uint8Array.from(a);
            b[0] = 9;
            return a[0] + "|" + b[0];
            """));

    [Theory]
    [InlineData("const a = [1, 2, 3]; return J(Uint8Array.from(a, (v: number) => { a[1] = 100; return v; }));", "1,2,3")]
    [InlineData("const a = [1, 2]; return J(Uint8Array.from(a, (v: number) => { a.push(7); return v; }));", "1,2")]
    [InlineData("const s = new Set([1, 2]); let n = 10; return J(Uint8Array.from(s, (v: any) => { s.add(n++); return v; }));", "1,2")]
    [InlineData("const b = new Uint8Array([1, 2]); return J(Uint8Array.from(b, (v: any) => { b[1] = 100; return v; }));", "1,2")]
    [InlineData("const o: any = { length: 2, 0: 1, 1: 2 }; return J(Uint8Array.from(o, (v: any) => { o[1] = 9; return v; }));", "1,9")]
    public async Task IterablesAreCollectedFirstAndArrayLikesAreReadLive(string body, string expected) =>
        Assert.Equal(expected, await Main(body));

    [Theory]
    [InlineData("[0, 1]")]
    [InlineData("{ length: 2, 0: 0, 1: 1 } as any")]
    public async Task MappingAndConversionInterleave(string source) =>
        Assert.Equal("m0 c0 m1 c1 ", await Main($$"""
            let log = "";
            Uint8Array.from({{source}}, (v: any, i: number) => {
                log += "m" + i + " ";
                return { valueOf() { log += "c" + i + " "; return 1; } } as any;
            });
            return log;
            """));

    [Fact]
    public async Task AFailedConversionStopsTheMapping() =>
        Assert.Equal("TypeError:1", await Main("""
            let calls = 0;
            try { Uint8Array.from([1, 2, 3], (v: number) => { calls++; return 1n as any; }); }
            catch (e: any) { return e.name + ":" + calls; }
            return "no throw";
            """));

    [Theory]
    [InlineData("Uint8Array.from(undefined as any)")]
    [InlineData("Uint8Array.from(null as any)")]
    [InlineData("Uint8Array.from([1], 5 as any)")]
    [InlineData("Uint8Array.from([1], null as any)")]
    [InlineData("Uint8Array.from(new Set<number>(), null as any)")]
    [InlineData("Uint8Array.from({ length: 0 } as any, null as any)")]
    [InlineData("Uint8Array.from('' as any, null as any)")]
    [InlineData("Uint8Array.from([1], C as any)")]
    public async Task InvalidFromThrowsACatchableTypeError(string call) =>
        Assert.Equal("TypeError", await Main(
            $"try {{ {call}; }} catch (e: any) {{ return e.name; }} return \"no throw\";", "class C {}"));

    [Fact]
    public async Task TheMapperIsCheckedBeforeTheSourceIsRead() =>
        Assert.Equal("TypeError|0", await Main("""
            let reads = 0;
            const o: any = { length: { valueOf() { reads++; return 1; } } };
            try { Uint8Array.from(o, 5 as any); } catch (e: any) { return e.name + "|" + reads; }
            return "no throw";
            """));

    [Theory]
    [InlineData("const a = [1, 2, 3]; return J(Uint8Array.of(...a));", "1,2,3")]
    [InlineData("const a = [1, 2]; return J(Uint8Array.of(9, ...a, 8));", "9,1,2,8")]
    [InlineData("const args: any = [[1, 2], (v: number) => v * 5]; return J(Uint8Array.from(...(args as [number[], any])));", "5,10")]
    [InlineData("return J(Uint8Array.of?.(1, 2) as Uint8Array);", "1,2")]
    [InlineData("return J(Uint8Array.from?.([3]) as Uint8Array);", "3")]
    [InlineData("const a = [4]; return J(Uint8Array.of?.(...a) as Uint8Array);", "4")]
    // node throws a TypeError for a detached static; here the held value builds a Uint8Array.
    [InlineData("const f = Uint8Array.from; return J(f([1, 2]));", "1,2")]
    [InlineData("const g: any = Uint8Array.of; return J(g(3, 4));", "3,4")]
    [InlineData("const U = Uint8Array; return J(U.of(5)) + \";\" + J(U.from([6]));", "5;6")]
    [InlineData("const U = Uint8Array; const V: any = U; const W = V; return J(W.of(7));", "7")]
    [InlineData("const u: Uint8Array = Uint8Array.from([1]); return J(u);", "1")]
    public async Task SpreadOptionalCallAndValueUseWork(string body, string expected) =>
        Assert.Equal(expected, await Main(body));

    // A mutable binding that held, holds or may hold the constructor keeps ordinary member lookup.
    [Theory]
    [InlineData("let U: any = Uint8Array; const call = () => \"\" + U.of(1); U = { of: (x: number) => x + 7 }; return call();")]
    [InlineData("let U: any = { of: (x: number) => x + 7 }; if (1 > 2) { U = Uint8Array; } return \"\" + U.of(1);")]
    [InlineData("let U: any = { from: (x: number) => x + 7 }; const s = () => { U = Uint8Array; }; return \"\" + U.from(1);")]
    [InlineData("let U: any = Uint8Array; function call(): string { return \"\" + U.from(1); } U = { from: (x: number) => x + 7 }; return call();")]
    [InlineData("let U: any = { of: (x: number) => x + 7 }; if (1 > 2) { U = Uint8Array; } const n: number = U.of(1); return \"\" + n;")]
    [InlineData("let U: any = Uint8Array; let r = \"\"; for (let i = 0; i < 2; i++) { if (i > 0) { r += \"\" + U.of(1); } U = { of: (x: number) => x + 7 }; } return r;")]
    [InlineData("var U: any = { of: (x: number) => x + 7 }; if (1 > 2) { U = Uint8Array; } return \"\" + U.of(1);")]
    [InlineData("let U: any = { of: (x: number) => x + 7 }; if (1 > 2) { U = Uint8Array; } const V = U; return \"\" + V.of(1);")]
    public async Task MutableBindingsAreNotTreatedAsTheConstructor(string body) =>
        Assert.Equal("8", await Main(body));

    [Fact]
    public async Task AModuleLevelMutableBindingIsNotTreatedAsTheConstructor() =>
        Assert.Equal("8", await Rt08Harness.Run<string>("""
            let U: any = Uint8Array;
            function call(): string { return "" + U.of(1); }
            export function main(): string { U = { of: (x: number) => x + 7 }; return call(); }
            """));

    [Theory]
    [InlineData("J(Uint8Array.from(new URLSearchParams('a=1&b=2') as any))", "0,0")]
    [InlineData("J(Uint8Array.from(new URLSearchParams('a=1&b=2') as any, (p: any, i: number) => Number(p[1]) * 10 + i))", "10,21")]
    public async Task SearchParamsPairsAreTheElements(string expression, string expected) =>
        Assert.Equal(expected, await Main($"return {expression};"));

    [Fact]
    public async Task SearchParamsAreCollectedBeforeMapping() =>
        Assert.Equal("1,2", await Main("""
            const q = new URLSearchParams("a=1&b=2");
            return J(Uint8Array.from(q as any, (p: any) => { q.append("c", "9"); return Number(p[1]); }));
            """));

    [Fact]
    public async Task TheStaticAsAnArrayCallbackThrowsACatchableTypeError() =>
        Assert.Equal("TypeError", await Caught("[1, 2].map(Uint8Array.from as any)"));

    [Theory]
    [InlineData("u.of(2, 3)", "of")]
    [InlineData("u.from([2, 3])", "from")]
    public void InstancesHaveNoStatics(string call, string member) =>
        Assert.Contains(Rt08Harness.Errors($"export function main(): number {{ const u = new Uint8Array(1); {call}; return 0; }}"),
            e => e.Contains($"No member '{member}'"));

    [Fact]
    public void UserSubclassMembersAreUnaffected() =>
        Assert.Empty(Rt08Harness.Errors("""
            class P extends Uint8Array { from(): string { return "x"; } of(): number { return 1; } }
            export function main(): number { return 0; }
            """));

    [Fact]
    public async Task AUserClassNamedUint8ArrayKeepsItsOwnStatics() =>
        Assert.Equal("mine 1|mine 2", await Rt08Harness.Run<string>("""
            class Uint8Array {
                static of(a: number): string { return "mine " + a; }
                static from(a: number): string { return "mine " + a; }
            }
            export function main(): string { return Uint8Array.of(1) + "|" + Uint8Array.from(2); }
            """));
}

// Only construction of the other typed arrays is rejected: the names keep working as annotations and as user types.
public sealed class UnsupportedTypedArrayTests
{
    [Theory]
    [InlineData("Int8Array")]
    [InlineData("Uint16Array")]
    [InlineData("Int16Array")]
    [InlineData("Uint32Array")]
    [InlineData("Int32Array")]
    [InlineData("Float16Array")]
    [InlineData("Float32Array")]
    [InlineData("Float64Array")]
    [InlineData("BigInt64Array")]
    [InlineData("BigUint64Array")]
    public void ConstructionIsReportedOncePerSite(string name)
    {
        var error = Assert.Single(Rt08Harness.Errors(
            $"export function main(): number {{ const a: {name} = new {name}(2); return 0; }}"));
        Assert.Equal($"{name} is not supported yet: Uint8Array is the only typed array", error);
    }

    [Theory]
    [InlineData("function unused(a: Float32Array): number { return 0; }")]
    [InlineData("type V = Float32Array | number[];")]
    [InlineData("const x: Int32Array | null = null;")]
    [InlineData("function cast(x: any): number { const y = x as Uint16Array; return 0; }")]
    [InlineData("function generic<T extends Float32Array>(x: T): number { return 0; }")]
    public async Task AnnotationsStillCompileAndRun(string declaration) =>
        Assert.Equal("1", await Rt08Harness.Run<string>(declaration + "\nexport function main(): string { return \"1\"; }"));

    [Fact]
    public async Task AnInterfaceWithAnOptionalTypedArrayStillRuns() =>
        Assert.Equal("1", await Rt08Harness.Run<string>("""
            interface Mesh { verts?: Float32Array; n: number }
            export function main(): string { const m: Mesh = { n: 1 }; return "" + m.n; }
            """));

    [Theory]
    [InlineData("class Int8Array { n = 3; }\nexport function main(): string { return \"\" + new Int8Array().n; }")]
    [InlineData("export function main(): string { return \"\" + new Int8Array().n; }\nclass Int8Array { n = 3; }")]
    [InlineData("export function main(): string { class Int8Array { n = 3; } return \"\" + new Int8Array().n; }")]
    public async Task UserClassesWithTheseNamesStillWork(string source) =>
        Assert.Equal("3", await Rt08Harness.Run<string>(source));

    // The library file sorts after the importer in the second row.
    [Theory]
    [InlineData("lib", "export class Int8Array { n = 7; }",
        "import { Int8Array } from \"./lib\"; export function main(): string { return \"\" + new Int8Array().n; }", "7")]
    [InlineData("zlib", "export class Float64Array { n = 9; }",
        "import { Float64Array } from \"./zlib\"; export function main(): string { return \"\" + new Float64Array().n; }", "9")]
    [InlineData("lib", "export type Float32Array = number[];",
        "import { Float32Array } from \"./lib\"; export function main(): string { const a: Float32Array = [1]; return \"\" + a.length; }", "1")]
    public async Task ImportedTypesWithTheseNamesStillWork(string module, string library, string app, string expected)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt78-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, module + ".ts"), library);
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"), app);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName).BuildAsync();
            Assert.Equal(expected, await runtime.InvokeAsync<string>("app", "main"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}

// Allocation is measured process wide, so these run alone. Every length here is small on purpose.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class Uint8ArrayStaticQuotaTests
{
    private const string Name = "Uint8Array static quotas";

    [Collection(Name)]
    public sealed class Cases
    {
        private static async Task<(string Result, long Allocated)> Measure(string body)
        {
            long before = 0;
            var result = await Rt08Harness.Run<string>("export function main(): string { " + body + " }", builder =>
            {
                builder.ConfigureLimits(limits =>
                {
                    limits.MaximumMemoryBytes = 200_000;
                    limits.MaximumInstructions = 5_000;
                });
                before = GC.GetTotalAllocatedBytes(true);
            });
            return (result, GC.GetTotalAllocatedBytes(true) - before);
        }

        [Theory]
        [InlineData("Uint8Array.from({ length: 500000 } as any)")]
        [InlineData("Uint8Array.from({ length: 500000 } as any, (v: any) => v)")]
        [InlineData("Uint8Array.from({ length: { valueOf() { return 500000; } } } as any)")]
        public async Task AnArrayLikeThatCannotFitIsARangeErrorBeforeAllocating(string call)
        {
            var (result, allocated) = await Measure(
                $"try {{ {call}; }} catch (e: any) {{ return e.name; }} return \"no throw\";");
            Assert.Equal("RangeError", result);
            // Collecting the 500000 elements first allocates more than 20 MB; building the runtime stays well below.
            Assert.InRange(allocated, 0, 8_000_000);
        }

        [Theory]
        [InlineData("Uint8Array.from({ length: 100000 } as any)")]
        [InlineData("Uint8Array.from({ length: 100000 } as any, (v: any) => v)")]
        [InlineData("Uint8Array.from((function* () { while (true) yield 1; })() as any, (v: any) => v)")]
        public async Task CollectionAndMappingAreCharged(string call)
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => Measure($"{call}; return \"done\";"));
            Assert.Contains("limit exceeded", error.Message);
        }
    }
}
