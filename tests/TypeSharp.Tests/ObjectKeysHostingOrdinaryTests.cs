using TypeSharp.Hosting;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class ObjectKeysHostingOrdinaryTests
{
    [Fact]
    public async Task ObjectKeysUsesActualValuesAndVmLimits()
    {
        var directory = Directory.CreateTempSubdirectory("object-keys-ordinary-");
        try
        {
            string file = Path.Combine(directory.FullName, "input.ts");
            string helper = Path.Combine(directory.FullName, "helper.ts");
            File.WriteAllText(helper, """
                export function make(): any {
                    let o = { beta: 1, alpha: 2, gamma: 3 };
                    delete o["alpha"]; o["alpha"] = 4; return o;
                }
                export const initial: any = make();
                """);
            File.WriteAllText(file, """
                export function direct(s: string): any { return Object.keys(s); }
                export function computed(s: string): any { const a = Object; const b = a; return b.keys(s); }
                export function extracted(s: string): any { const a = Object; const k = a.keys; return k(s); }
                export function limited(s: string): any {
                    try { return Object.keys(s); }
                    catch (e) { const error: any = e; return error.name; }
                }
                export function control(s: string): any { return s; }
                """);
            TsValue[] input = [TsValue.FromString("Ada😀")];
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(file).BuildAsync();
            foreach (string name in new[] { "direct", "computed", "extracted", "limited" })
            {
                var result = Assert.IsType<TsArrayValue>(runtime.Invoke(name, input)).Value;
                Assert.Equal(5, result.Count);
                for (int i = 0; i < result.Count; i++)
                {
                    Assert.False(result.IsHole(i));
                    Assert.Equal(i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        Assert.IsType<TsStringValue>(result.Get(i)).Value);
                }
            }

            var linked = Path.Combine(directory.FullName, "entry.ts");
            File.WriteAllText(linked, """
                import { make, initial } from "./helper";
                export function first(): any { const keys = Object.keys; return JSON.stringify(keys(initial)); }
                export function fresh(): any { const keys = Object.keys; return JSON.stringify(keys(make())); }
                export function carry(): any { return make(); }
                export function inspect(o: any): any {
                    const keys = Object.keys;
                    try { return JSON.stringify(keys(o)); }
                    catch (e) { const error: any = e; return error.name; }
                }
                """);
            await using var merged = await new TypeSharpRuntimeBuilder().AddSourceFile(linked).AddSourceFile(helper)
                .BuildAsync();
            Assert.Equal("""["beta","gamma","alpha"]""", Assert.IsType<TsStringValue>(merged.Invoke("first")).Value);
            var older = Assert.IsType<TsObjectValue>(merged.Invoke("carry"));
            Assert.Equal("TypeError", Assert.IsType<TsStringValue>(merged.Invoke("inspect", [older])).Value);
            Assert.Equal("""["beta","gamma","alpha"]""", Assert.IsType<TsStringValue>(merged.Invoke("fresh")).Value);

            // Same invocation/setup, same small live input; empty succeeds and
            // only the additional retained result data crosses the memory ceiling.
            await using var memory = await new TypeSharpRuntimeBuilder().AddSourceFile(file)
                .ConfigureLimits(limits => limits.MaximumMemoryBytes = 384).BuildAsync();
            Assert.Empty(Assert.IsType<TsStringValue>(memory.Invoke("control", [TsValue.FromString("")])).Value);
            Assert.Equal(0, Assert.IsType<TsArrayValue>(memory.Invoke("limited", [TsValue.FromString("")])).Value.Count);
            Assert.Equal("RangeError", Assert.IsType<TsStringValue>(memory.Invoke("limited", input)).Value);

            // A receiverless empty call passes these bytecode steps. The same
            // call on a few code units exhausts the native work debit.
            await using var steps = await new TypeSharpRuntimeBuilder().AddSourceFile(file)
                .ConfigureLimits(limits => limits.MaximumInstructions = 10).BuildAsync();
            Assert.Equal(0, Assert.IsType<TsArrayValue>(steps.Invoke("direct", [TsValue.FromString("")])).Value.Count);
            Assert.Equal("Ada😀", Assert.IsType<TsStringValue>(steps.Invoke("control", input)).Value);
            Assert.Equal("Execution limit exceeded",
                Assert.Throws<InvalidOperationException>(() => steps.Invoke("direct", input)).Message);

            await using var canceled = await new TypeSharpRuntimeBuilder().AddSourceFile(file)
                .ConfigureLimits(limits => limits.ExecutionTimeout = TimeSpan.Zero).BuildAsync();
            Assert.ThrowsAny<OperationCanceledException>(() => canceled.Invoke("direct", input));
        }
        finally { directory.Delete(recursive: true); }
    }
}
