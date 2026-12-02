using Xunit;

namespace TypeSharp.Tests;

// RT-09: `await` unwraps Awaited<T> (Promise recursively, per union member).
public sealed class AwaitedUnionTests
{
    private const string Prelude = """
        class Response { status: number; constructor(s: number) { this.status = s; } }
        function f(a: number): Response | Promise<Response> {
            if (a > 0) return new Response(a);
            return (async (): Promise<Response> => new Response(0))();
        }
        """;

    [Fact]
    public async Task AwaitOfResponseOrPromiseYieldsResponse()
    {
        Assert.Equal("2,0", await Rt08Harness.Run<string>(Prelude + """

            export async function main(): Promise<string> {
                const r = await f(2);
                const z: Response = await f(0);
                return "" + r.status + "," + z.status;
            }
            """));
    }

    [Fact]
    public async Task FunctionTypedValueAndCallbackParameterAreAwaited()
    {
        Assert.Equal("56", await Rt08Harness.Run<string>(Prelude + """

            type H = (a: number) => Response | Promise<Response>;
            async function run(h: H): Promise<number> { const r = await h(4); return r.status + 1; }
            export async function main(): Promise<string> {
                const x = await run((a: number): Response => new Response(a));
                const h: H = f;
                const y = await h(5);
                return "" + x + (y.status + 1);
            }
            """));
    }

    [Fact]
    public void AsyncLambdaIsAcceptedWhereResponseOrPromiseCallbackExpected()
    {
        Assert.Empty(Rt08Harness.Errors(Prelude + """

            function reg(cb: (n: number) => Response | Promise<Response>): void {}
            reg(async (n: number) => new Response(n));
            reg(async (n) => new Response(n));
            reg((n: number) => new Response(n));
            const x: Response = await f(1);
            """));
    }

    [Fact]
    public async Task AsyncFunctionDeclaredWithUnionReturnIsPromiseOfAwaited()
    {
        Assert.Equal("3", await Rt08Harness.Run<string>(Prelude + """

            async function g(a: number): Promise<Response> { return a > 0 ? new Response(a) : await f(a); }
            export async function main(): Promise<string> {
                const r: Response = await g(3);
                return "" + r.status;
            }
            """));
        // contextual union does not nest: Promise<number | string>
        Assert.Empty(Rt08Harness.Errors("""
            const h: () => number | string = (): number | string => 1;
            const p = async (): Promise<number | string> => 1;
            async function main(): Promise<void> { const v: number | string = await p(); }
            """));
    }

    [Fact]
    public void AwaitMapsOverUnionMembersAndKeepsNullAndAny()
    {
        Assert.Empty(Rt08Harness.Errors("""
            async function main(a: number | Promise<number>, b: Promise<number> | null, c: any): Promise<void> {
                const x: number = await a;
                const y: number | null = await b;
                const z: any = await c;
            }
            """));
        var errors = Rt08Harness.Errors("""
            async function main(a: string | Promise<number>): Promise<void> { const n: number = await a; }
            """);
        Assert.Contains(errors, e => e.Contains("string | number") && e.Contains("number"));
    }

    [Fact]
    public void NegativeCasesStillError()
    {
        var errors = Rt08Harness.Errors(Prelude + """

            async function main(): Promise<void> { const n: number = await f(1); }
            """);
        Assert.Single(errors);
        Assert.Contains("cannot assign Response to number", errors[0]);
        Assert.Single(Rt08Harness.Errors(Prelude + """

            async function main(): Promise<void> { const n: number = await (f(1) as Response | Promise<number>); }
            """));
    }

    [Fact]
    public void NonPromiseWarningOnlyWhenNoMemberIsPromise()
    {
        Assert.Equal(1, Rt08Harness.Warnings("async function main(): Promise<void> { const v = await 5; }", "Awaiting non-promise"));
        Assert.Equal(0, Rt08Harness.Warnings(Prelude + "\nasync function main(): Promise<void> { const v = await f(1); }", "Awaiting non-promise"));
    }

    [Fact]
    public async Task GenericPromiseWithUnionArgumentIsFlattened()
    {
        Assert.Equal("7", await Rt08Harness.Run<string>(Prelude + """

            async function w<T>(p: T | Promise<T>): Promise<T> { return await p; }
            export async function main(): Promise<string> {
                const r = await w<Response>(new Response(7));
                return "" + r.status;
            }
            """));
    }
}
