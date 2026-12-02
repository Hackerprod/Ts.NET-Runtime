using TypeSharp.Hosting;
using TypeSharp.Interop.Marshalling;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-25: an absent own property reads `undefined` (never `null`); an explicit `null` stays `null`.
public sealed class AbsentIsUndefinedTests
{
    private static Task<string> Run(string source) =>
        Rt08Harness.Run<string>("function J(a: any[]): string { return a.join(\",\"); }\n" + source);

    [Fact]
    public async Task AbsentKeyOnAnyBagLiteralAndJsonParseIsUndefined()
    {
        Assert.Equal("true,false,true,undefined,undefined", await Run("""
            function probe(o: any): string {
                return J([o.m === undefined, o.m === null, o.m == null, typeof o.m, "" + o.m]);
            }
            export function main(): string { return probe({}); }
            """));
        Assert.Equal("true,false,true,undefined,undefined", await Run("""
            function probe(o: any): string {
                return J([o.m === undefined, o.m === null, o.m == null, typeof o.m, `${o.m}`]);
            }
            export function main(): string { return probe({ other: 5 }); }
            """));
        Assert.Equal("true,false,true,undefined,undefined", await Run("""
            function probe(o: any): string {
                return J([o.m === undefined, o.m === null, o.m == null, typeof o.m, "" + o.m]);
            }
            export function main(): string { return probe(JSON.parse('{"a":1}')); }
            """));
    }

    [Fact]
    public async Task ExplicitNullStaysNull()
    {
        Assert.Equal("true,false,null,true,true", await Run("""
            function probe(o: any): string {
                return J([o.n === null, o.n === undefined, "" + o.n, o.n == null, "n" in o]);
            }
            export function main(): string { return probe({ n: null }); }
            """));
        Assert.Equal("true,false,true,true", await Run("""
            export function main(): string {
                const p: any = JSON.parse('{"a":null}');
                return J([p.a === null, p.b === null, p.b === undefined, "a" in p]);
            }
            """));
    }

    [Fact]
    public async Task DeleteAndPresenceStayConsistentWithUndefinedReads()
    {
        Assert.Equal("true,false,false,0", await Run("""
            export function main(): string {
                const o: any = { a: 1 };
                delete o.a;
                return J([o.a === undefined, o.a === null, "a" in o, Object.keys(o).length]);
            }
            """));
        Assert.Equal("{\"x\":1},true,true,[\"u\",\"x\"]", await Run("""
            export function main(): string {
                const o: any = { x: 1, u: undefined };
                return J([JSON.stringify(o), "u" in o, o.u === undefined, JSON.stringify(Object.keys(o).sort())]);
            }
            """));
    }

    [Fact]
    public async Task UninitialisedClassFieldIsAbsentAndUndefined()
    {
        Assert.Equal("true,false,true,true,false,{},undefined", await Run("""
            class A { x: number; s: string; o: any; }
            export function main(): string {
                const a = new A();
                const v: any = a;
                return J([v.x === undefined, v.x === null, v.s === undefined, v.o === undefined, "x" in v, JSON.stringify(a), typeof v.o]);
            }
            """));
    }

    [Fact]
    public async Task LobbyClassPattern()
    {
        Assert.Equal("true,true,true,true,true,true,{\"members\":null},undefined", await Run("""
            class Member { id: number = 1; }
            class Lobby {
                members: Member[] | null = null;
                owner: string;
                count: number;
                opt?: number;
            }
            export function main(): string {
                const l = new Lobby();
                const v: any = l;
                return J([l.members === null, v.owner === undefined, v.count === undefined, v.opt === undefined,
                        v.owner == null, "owner" in v ? false : true, JSON.stringify(l), "" + v.owner]);
            }
            """));
    }

    [Fact]
    public async Task RecordPushIfUndefinedPatternWorks()
    {
        Assert.Equal("{\"g\":[4,5]}", await Run("""
            export function main(): string {
                const g: Record<string, number[]> = {};
                const k = "g";
                const xs = [4, 5];
                for (const x of xs) {
                    if (g[k] === undefined) { g[k] = []; }
                    g[k].push(x);
                }
                return JSON.stringify(g);
            }
            """));
    }

    [Fact]
    public async Task ArraysAndIn()
    {
        Assert.Equal("false,false,false,true,true,false", await Run("""
            export function main(): string {
                const a: any = [1];
                a[2] = undefined;
                return J(["foo" in a, a[5] === null, "5" in a, "length" in a, "2" in a, "1" in a]);
            }
            """));
        Assert.Equal("true,false", await Run("""
            export function main(): string {
                const a: any = [1, 2];
                return J([a[5] === undefined, a[5] === null]);
            }
            """));
    }

    [Fact]
    public async Task NumberOperandsNeverEqualNullishLiterals()
    {
        Assert.Equal("false,false,false,true,true,false,false,true", await Run("""
            export function main(): string {
                const z: number = 0;
                return J([z === undefined, z === null, z == null, z != null, 5 !== undefined,
                        0 === undefined, 0 == null, 0 !== null]);
            }
            """));
    }

    [Fact]
    public async Task TypedNullableNumbersHoldingZeroStayNonNullish()
    {
        Assert.Equal("false,false,true,false,false", await Run("""
            function a(n: number | null): string { return J([n === null, n == null, n !== null]); }
            function b(n: number | undefined): string { return J([n === undefined, n == null]); }
            export function main(): string {
                const z: number | null = 0;
                const y: number | undefined = 0;
                return a(z) + "," + b(y);
            }
            """));
    }

    [Fact]
    public async Task DeclaredIntegerFieldsUninitialisedAreUndefined()
    {
        Assert.Equal("true,true,false,false,true", await Run("""
            class N { a: int32; b: int64; z: float64 = 0; q: int32 = 0; }
            export function main(): string {
                const n = new N();
                return J([n.a === undefined, n.b === undefined, n.z === undefined, n.q === undefined, n.a == null]);
            }
            """));
    }

    [Fact]
    public async Task SwitchMatchesUndefinedNotNullForAbsentKey()
    {
        Assert.Equal("U,N", await Run("""
            function kind(o: any): string {
                switch (o.k) {
                    case null: return "N";
                    case undefined: return "U";
                    default: return "D";
                }
            }
            export function main(): string { return kind({}) + "," + kind({ k: null }); }
            """));
    }

    [Fact]
    public async Task HostObjectNullAndAbsentMembers()
    {
        var dir = Directory.CreateTempSubdirectory("ts-rt25-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "app.ts"), """
                function J(a: any[]): string { return a.join(","); }
                export function main(): string {
                    const x: any = getObj();
                    return J([x.NullProp === null, x.absent === undefined, x.absent === null, x.absent == null, x.NullProp == null, x.Num === 7]);
                }
                """);
            await using var runtime = await new TypeSharpRuntimeBuilder()
                .AddSourceDirectory(dir)
                .RegisterHostFunction("h", "getObj", _ => Marshaller.FromManaged(new HostBag()))
                .BuildAsync();
            Assert.Equal("true,true,false,true,true,true", await runtime.InvokeAsync<string>("app", "main"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void HostGetFieldOfAbsentKeyIsVoidAndMarshalsToNull()
    {
        var wrapped = Assert.IsType<TsObjectValue>(Marshaller.FromManaged(new HostBag()));
        Assert.IsType<TsVoid>(wrapped.Value.GetField("absent"));
        Assert.Null(Marshaller.ToManaged(wrapped.Value.GetField("absent"), typeof(object)));
        Assert.IsType<TsNull>(wrapped.Value.GetField("NullProp"));
        Assert.Same(TsValue.Void, new TsObject("X").GetField("anything"));
    }

    private sealed class HostBag
    {
        public string? NullProp { get; set; }
        public int Num { get; set; } = 7;
    }
}
