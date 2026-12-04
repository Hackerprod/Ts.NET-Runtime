using System.Reflection;
using TypeSharp.Hosting;
using TypeSharp.VM.Memory;
using Xunit;
using VmEngine = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.Tests;

// RT-85: the memory ledger belongs to one call of a runtime, and a refused call leaves the runtime usable.
public sealed class MemoryQuotaHostingTests
{
    private const string Source = """
        let items: number[] = [];
        let sparse: number[] = [7];
        export function warm(): number { return 0; }
        export function churn(): number { const a: number[] = []; for (let i = 0; i < 1000; i++) a.push(i); return a.length; }
        export function keep(): number { items.push(items.length); return items.length; }
        export function mark(): number { sparse[sparse.length + 2] = sparse.length; return sparse.length; }
        export function blow(): number { const a: number[] = []; for (let i = 0; i < 50000; i++) { a.push(i); if (i == 0) { items.push(-1); sparse[sparse.length + 1] = -1; } } return a.length; }
        export function read(): string { return items.length + ":" + items[items.length - 1] + "/" + sparse.length + ":" + sparse[0] + "," + sparse[1] + "," + sparse[sparse.length - 1]; }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheLedgerStartsAgainOnEveryCall(bool async) => await With(async runtime =>
    {
        await Call(runtime, "warm", async);
        var charges = new List<long>();
        // Without the reset a 100,000 byte quota would not survive a dozen of these.
        for (int i = 0; i < 100; i++)
        {
            Assert.Equal(1000, Number(await Call(runtime, "churn", async)));
            charges.Add(Ledger(runtime));
        }
        Assert.Single(charges.Distinct());
        Assert.InRange(charges[0], 8 * 1024, 20_000);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AModuleArrayThatGrowsAcrossCallsIsChargedOnlyWhenItGrows(bool async) => await With(async runtime =>
    {
        await Call(runtime, "warm", async);
        var charges = new List<long>();
        for (int i = 1; i <= 100; i++)
        {
            Assert.Equal(i, Number(await Call(runtime, "keep", async)));
            charges.Add(Ledger(runtime));
        }
        long flat = charges.Min();
        // A call that doubles the array pays for the whole new buffer: the old one belonged to an earlier ledger.
        Assert.Equal(new[] { 0, 1, 2, 4, 8, 16, 32, 64 }, Enumerable.Range(0, 100).Where(i => charges[i] != flat));
        Assert.Equal(flat + 8 * 128, charges[64]);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheNextCallAfterARefusalReadsAndWritesTheSameState(bool async) => await With(async runtime =>
    {
        await Call(runtime, "keep", async);
        await Call(runtime, "mark", async);
        for (int round = 0; round < 3; round++)
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Call(runtime, "blow", async));
            Assert.StartsWith("Memory limit exceeded", refused.Message);
        }
        // The refused calls kept what they wrote before the refusal; script state is not rolled back.
        Assert.Equal(5, Number(await Call(runtime, "keep", async)));
        Assert.Equal(13, Number(await Call(runtime, "mark", async)));
        Assert.Equal("5:4/13:7,undefined,10", (await Call(runtime, "read", async))?.ToString());
    });

    [Fact]
    public void ArrayCapacityArithmeticDoesNotOverflow()
    {
        Assert.Equal(Array.MaxLength, TsArray.PlanCapacity(1 << 30, (1L << 30) + 1, 9, 0, long.MaxValue));
        Assert.Equal(Array.MaxLength, TsArray.PlanCapacity(Array.MaxLength - 1, Array.MaxLength, 8, 8L * (Array.MaxLength - 1), long.MaxValue));
        Assert.Equal(2_000_000_000, TsArray.PlanCapacity(4, 2_000_000_000, 9, 0, long.MaxValue));
        Refusal(() => TsArray.PlanCapacity(4, 2_000_000_000, 8, 32, 100_000));
        Refusal(() => TsArray.PlanCapacity(1 << 29, (1L << 29) + 1, 9, 0, 1L << 20));
        Assert.Contains("Array length", Assert.Throws<InvalidOperationException>(
            () => TsArray.PlanCapacity(Array.MaxLength, Array.MaxLength + 1L, 8, 0, long.MaxValue)).Message);
        Assert.Contains("Array length", Assert.Throws<InvalidOperationException>(
            () => TsArray.PlanCapacity(4, int.MaxValue + 1L, 8, 0, long.MaxValue)).Message);
    }

    [Fact]
    public void ArrayCapacityOnlyNeedsRoomForTheAddedBytes()
    {
        Assert.Equal(2048, TsArray.PlanCapacity(1024, 1025, 8, 8192, 8192)); // double: only the new half
        Assert.Equal(1152, TsArray.PlanCapacity(1024, 1025, 8, 8192, 8191)); // an eighth more
        Assert.Equal(1152, TsArray.PlanCapacity(1024, 1025, 8, 8192, 1024));
        Refusal(() => TsArray.PlanCapacity(1024, 1025, 8, 8192, 1023)); // never one slot at a time
        Refusal(() => TsArray.PlanCapacity(1024, 1025, 8, 0, 8192)); // an unpaid buffer is paid in full
        Assert.Equal(1500, TsArray.PlanCapacity(4, 1500, 8, 32, 8 * 1500 - 32));
        Assert.Equal(1, TsArray.PlanCapacity(0, 1, 8, 0, 8));
        Refusal(() => TsArray.PlanCapacity(0, 1, 8, 0, -5));
    }

    [Fact]
    public void ChargingAHostArrayDoesNotMakeItAnOrdinaryScriptArray()
    {
        var vm = new VmEngine();
        var array = new TsArray();
        array.ChargeGrowthTo(vm.Heap);
        for (int i = 0; i < 100; i++) array.Add(TsValue.FromInt32(i));
        Assert.Equal(8 * 128, vm.Heap.LogicalBytes);
        Assert.False(array.IsLiveOrdinaryArray(vm.Heap));
        var owned = vm.Heap.AllocateArray(0);
        for (int i = 0; i < 100; i++) owned.Add(TsValue.FromInt32(i));
        Assert.True(owned.IsLiveOrdinaryArray(vm.Heap));
    }

    private static void Refusal(Action action) =>
        Assert.StartsWith("Memory limit exceeded", Assert.Throws<InvalidOperationException>(action).Message);

    private static async Task With(Func<TypeSharpRuntime, Task> body)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt85-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"), Source);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .ConfigureLimits(limits => { limits.MaximumMemoryBytes = 100_000; limits.MaximumInstructions = 5_000_000; })
                .BuildAsync();
            await body(runtime);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task<object?> Call(TypeSharpRuntime runtime, string name, bool async) =>
        async ? await runtime.InvokeAsync<object>("app", name) : runtime.Invoke(name);

    private static double Number(object? value) => value is TsValue script
        ? double.Parse(script.ToString()!, System.Globalization.CultureInfo.InvariantCulture)
        : Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);

    private static long Ledger(TypeSharpRuntime runtime) =>
        ((VmEngine)typeof(TypeSharpRuntime).GetField("_interpreter", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(runtime)!).Heap.LogicalBytes;
}
