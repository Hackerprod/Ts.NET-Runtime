using Xunit;

namespace TypeSharp.Tests;

// RT-54: `e.toString()` on Error values, typed and through `any`.
public sealed class ErrorToStringTests
{
    private static Task<string> Run(string source) => Rt08Harness.Run<string>(source);

    [Fact]
    public async Task TypedErrorToString() =>
        Assert.Equal("Error: x", await Run("export function main(): string { const e = new Error('x'); return e.toString(); }"));

    [Fact]
    public async Task BuiltinSubclassesUseTheirOwnName()
    {
        Assert.Equal("TypeError: x", await Run("export function main(): string { return new TypeError('x').toString(); }"));
        Assert.Equal("RangeError: r", await Run("export function main(): string { const e = new RangeError('r'); return e.toString(); }"));
    }

    [Fact]
    public async Task UserSubclassInheritsToString() =>
        Assert.Equal("Error: q", await Run("class F extends Error { constructor() { super('q'); } } export function main(): string { return new F().toString(); }"));

    [Fact]
    public async Task NameOverrideIsReflected() =>
        Assert.Equal("FF: q", await Run("class F extends Error { constructor() { super('q'); this.name = 'FF'; } } export function main(): string { const e: any = new F(); return e.toString(); }"));

    [Fact]
    public async Task EmptyMessageIsJustTheName() =>
        Assert.Equal("Error", await Run("export function main(): string { return new Error().toString(); }"));

    [Fact]
    public async Task CaughtValueTypedAsAnyWorks() =>
        Assert.Equal("Error: boom", await Run("export function main(): string { try { throw new Error('boom'); } catch (e: any) { return e.toString(); } }"));

    [Fact]
    public async Task ConcatenationAndTemplateStillWork() =>
        Assert.Equal("Error: a|Error: a", await Run("export function main(): string { const e = new Error('a'); return e.toString() + '|' + `${e}`; }"));

    [Fact]
    public async Task UserOverrideIsRespectedOnTheSubclassType() =>
        Assert.Equal("custom", await Run("class F extends Error { constructor() { super('q'); } toString(): string { return 'custom'; } } export function main(): string { const e = new F(); return e.toString(); }"));

    [Fact]
    public async Task UserOverrideIsRespectedThroughAny() =>
        Assert.Equal("custom", await Run("class F extends Error { constructor() { super('q'); } toString(): string { return 'custom'; } } export function main(): string { const e: any = new F(); return e.toString(); }"));

    [Fact]
    public async Task NonErrorClassToStringKeepsWorking() =>
        Assert.Equal("mine", await Run("class P { toString(): string { return 'mine'; } } export function main(): string { const p: any = new P(); return p.toString(); }"));

    [Fact]
    public async Task NonErrorReceiversThroughAnyStillFail()
    {
        foreach (var value in new[] { "5", "'s'", "[1, 2]", "true" })
        {
            var message = await Assert.ThrowsAnyAsync<Exception>(() =>
                Run($"export function main(): string {{ const v: any = {value}; return v.toString(); }}"));
            Assert.Contains("toString", message.Message);
        }
    }

    [Fact]
    public void ToStringOnErrorTypeCompiles() =>
        Assert.Empty(Rt08Harness.Errors("export function main(): string { const e = new Error('x'); return e.toString(); }"));
}
