using Xunit;

namespace TypeSharp.Tests;

// RT-36 end to end: nested type arguments closed by `>>`, `>>>`, `>>=`, with shifts left intact.
public sealed class NestedGenericTypeArgumentTests
{
    [Fact]
    public async Task NestedArrayAnnotation()
    {
        Assert.Equal("2", await Rt08Harness.Run<string>("""
            export function main(): string {
                let a: Array<Array<number>> = [[1, 2], [3]];
                return "" + a[0].length;
            }
            """));
    }

    [Fact]
    public async Task NestedArrayAnnotationClosedByShiftEquals()
    {
        Assert.Equal("2", await Rt08Harness.Run<string>("""
            export function main(): string {
                let a: Array<Array<number>>= [[1, 2], [3]];
                return "" + a[0].length;
            }
            """));
    }

    [Fact]
    public async Task NestedMapConstruction()
    {
        Assert.Equal("7", await Rt08Harness.Run<string>("""
            export function main(): string {
                const m = new Map<string, Map<string, number>>();
                const inner = new Map<string, number>();
                inner.set("k", 7);
                m.set("a", inner);
                return "" + m.get("a")!.get("k");
            }
            """));
    }

    [Fact]
    public async Task ExplicitNestedCallTypeArguments()
    {
        Assert.Equal("2,1", await Rt08Harness.Run<string>("""
            function g<T>(x: T): T { return x; }
            export function main(): string {
                return "" + g<Array<Array<number>>>([[1, 2]])[0].length + "," + g<Array<number>>([1]).length;
            }
            """));
    }

    [Fact]
    public async Task PromiseOfPromiseReturn()
    {
        Assert.Equal("5", await Rt08Harness.Run<string>("""
            async function f(): Promise<Promise<number>> { return 5; }
            export async function main(): Promise<string> {
                const v = await f();
                return "" + v;
            }
            """));
    }

    [Fact]
    public async Task ShiftsAndComparisonsStillOperators()
    {
        Assert.Equal("false,2,15,4,true", await Rt08Harness.Run<string>("""
            export function main(): string {
                const a = 8;
                const b = 1;
                const c = 2;
                let y = 16;
                y >>= 2;
                return "" + (a < b >> c) + "," + (a >> c) + "," + (-16 >>> 28) + "," + y + "," + (a >= c);
            }
            """));
    }

    [Fact]
    public async Task ShiftAfterCommittedNestedTypeArguments()
    {
        Assert.Equal("false", await Rt08Harness.Run<string>("""
            function g<T>(x: T): T { return x; }
            export function main(): string {
                const a = 8;
                const r = (y: Array<Array<number>>) => a < 1 >> 2;
                return "" + (r([[1]]) && g<Array<Array<number>>>([[1]]).length < 3 >> 1);
            }
            """));
    }
}
