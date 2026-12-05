using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using VmEngine = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.Tests;

// RT-114: no memory or instruction limit unless the host sets one.
public sealed class DefaultLimitsTests
{
    [Fact]
    public void ADefaultContextHasNoQuotaAndNoInstructionBudget()
    {
        var vm = new VmEngine();
        using var context = vm.CreateContext();
        Assert.Equal(VMRuntimeLimits.Unlimited, context.Heap.MaxBytes);
        Assert.Equal(long.MaxValue, new TsHeap().MaxBytes);
        context.Charge(1L << 40); // the ledger only: nothing is allocated
        context.CheckMemory();
        context.Debit(1L << 40);
        context.IncrementInstruction();
    }

    [Fact]
    public async Task ALongLoopRunsToTheEnd() => Assert.Equal(1_500_000, await Rt08Harness.Run<int>("""
        export function main(): number { let n = 0; for (let i = 0; i < 1500000; i++) n = i + 1; return n; }
        """));

    // The interpreter's heap follows its limits object, also when the quota is set afterwards.
    [Fact]
    public async Task AQuotaSetAfterTheInterpreterWasBuiltIsEnforced()
    {
        await using var runtime = await ErrorTestSupport.BuildAsync(("app.ts",
            "export function main(): number { const keep: any[] = []; for (let i = 0; i < 20000; i++) keep.push([i]); return keep.length; }"));
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        var limits = new VMRuntimeLimits();
        var vm = new VmEngine(limits);
        Assert.Equal("20000", vm.Execute(image, "main")!.ToString());
        limits.MaximumMemoryBytes = 1 << 20;
        Assert.Equal(1 << 20, vm.Heap.MaxBytes);
        var refused = Assert.Throws<InvalidOperationException>(() => vm.Execute(image, "main"));
        Assert.StartsWith("Memory limit exceeded", refused.Message);
    }

    // Every native that compares what is left of a quota or a budget, with nothing left to compare against.
    [Fact]
    public async Task NativesRunWithUnlimitedMargins() => Assert.Equal("ok", await Rt08Harness.Run<string>("""
        export function main(): string {
            const text = "a,b".repeat(2);
            const parts: string[] = text.split(",");
            const parsed: any = JSON.parse('{"a":[1,2]}');
            const keys = Object.keys(parsed).join() + Object.entries(parsed).length;
            const found = /(b)/g.exec(text);
            const replaced = text.replace(/a/g, "x");
            const bytes = new TextEncoder().encode("hi");
            const url = encodeURIComponent("a b") + new URLSearchParams("a=1&b=2").toString();
            const date = new Date(0).toISOString() + String(new Date(0));
            const big = BigInt.asUintN(128, -1n);
            const list = [...text, ...parts];
            const view = Uint8Array.from([1, 2, 3]);
            const raw = String.raw`x${1}`;
            const all = "" + keys + found + replaced + bytes.length + url + date + big + list.slice(1).indexOf("b") + view.length + raw +
                Math.max([1] as any) + Number([2] as any);
            return all.length > 0 ? "ok" : "no";
        }
        """));
}
