using Xunit;

namespace TypeSharp.Tests;

/// <summary>RT-73 (4/5): a throw inside catch runs the finally (probe corpus, expected values from JS semantics).</summary>
public sealed class CatchProtectedByFinallyProbeTests
{
    public static IEnumerable<object[]> Cases() => new[]
    {
        new object[] { @"a07", @"Fb", @"let log = '';
let n = 0;
function f(): void { try { throw new Error('a') } catch (e: any) { throw new Error('b') } finally { log += 'F' } }
export function main(): string { try { f() } catch (e: any) { log += e.message } return log; }
" },
        new object[] { @"a58", @"FCa", @"let log = '';
let n = 0;
export function main(): string { try { try { throw new Error('a') } catch (e: any) { throw e } finally { log += 'F' } } catch (e: any) { log += 'C' + e.message } return log; }
" },
        new object[] { @"a84", @"swallowed", @"let log = '';
let n = 0;
function f(): string { try { throw new Error('a') } catch (e: any) { throw new Error('b') } finally { return 'swallowed' } }
export function main(): string { return f(); }
" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Probe(string name, string expected, string source) =>
        Assert.Equal(expected, await TryScript.Run(source));
}
