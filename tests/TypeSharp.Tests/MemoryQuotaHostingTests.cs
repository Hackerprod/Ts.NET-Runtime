using System.Reflection;
using TypeSharp.Hosting;
using TypeSharp.VM.Interpreter;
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

    [Theory]
    [InlineData(false, 100_000, 5_000_000, "Memory limit exceeded")]
    [InlineData(true, 100_000, 5_000_000, "Memory limit exceeded")]
    [InlineData(false, 4_000_000, 10_000, "Execution limit exceeded")]
    public async Task ARuntimeWhoseInitializationWasRefusedKeepsSayingSo(bool async, int memory, int instructions, string limit)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt85-init-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"), """
                const table: number[] = [];
                for (let i = 0; i < 20000; i++) table.push(i);
                const names: string[] = ["a"];
                export function main(): string { return table.length + "/" + names.length; }
                """);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .ConfigureLimits(limits => { limits.MaximumMemoryBytes = memory; limits.MaximumInstructions = instructions; })
                .BuildAsync();
            var first = await Assert.ThrowsAsync<InvalidOperationException>(() => Call(runtime, "main", async));
            Assert.StartsWith(limit, first.Message);
            for (int i = 0; i < 2; i++)
            {
                var later = await Assert.ThrowsAsync<TypeSharpModuleInitializationException>(() => Call(runtime, "main", async));
                Assert.StartsWith("Module initialization failed or was interrupted", later.Message);
                Assert.Contains(limit, later.Message);
                Assert.Same(first, later.InnerException);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void ArrayCapacityArithmeticDoesNotOverflow()
    {
        Assert.Equal(Array.MaxLength, TsArray.PlanCapacity(1 << 30, (1L << 30) + 1, 9, 0, long.MaxValue));
        Assert.Equal(Array.MaxLength, TsArray.PlanCapacity(Array.MaxLength - 1, Array.MaxLength, 8, 8L * (Array.MaxLength - 1), long.MaxValue));
        Assert.Equal(2_000_000_000, TsArray.PlanCapacity(4, 2_000_000_000, 9, 0, long.MaxValue));
        Refusal(() => TsArray.PlanCapacity(4, 2_000_000_000, 8, 32, 100_000));
        Refusal(() => TsArray.PlanCapacity(1 << 29, (1L << 29) + 1, 9, 0, 1L << 20));
        Assert.Equal("Invalid array length", TypeSharpScriptMessage(Assert.Throws<TsThrownException>(
            () => TsArray.PlanCapacity(Array.MaxLength, Array.MaxLength + 1L, 8, 0, long.MaxValue))));
        Assert.Equal("Invalid array length", TypeSharpScriptMessage(Assert.Throws<TsThrownException>(
            () => TsArray.PlanCapacity(4, int.MaxValue + 1L, 8, 0, long.MaxValue))));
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
        Assert.Equal(1125, TsArray.PlanCapacity(1000, 1001, 8, 8000, long.MaxValue, afterSpread: true));
        Assert.Equal(12, TsArray.PlanCapacity(8, 9, 8, 64, long.MaxValue, afterSpread: true));
        Assert.Equal(5000, TsArray.PlanCapacity(1000, 5000, 8, 8000, long.MaxValue, afterSpread: true));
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

    // Only the coercion runs here: nothing of these lengths is ever allocated.
    [Fact]
    public void ArrayLikeLengthsAboveTheClrArrayLimitAreRangeErrors()
    {
        TsValue[] huge =
        [
            TsValue.FromInt64(3_000_000_000), TsValue.FromInt64(long.MaxValue), TsValue.FromUInt64(ulong.MaxValue),
            TsValue.FromFloat64(double.PositiveInfinity), TsValue.FromFloat64(1e300), TsValue.FromFloat32(3e9f),
            TsValue.FromDecimal(decimal.MaxValue), TsValue.FromString("Infinity"), TsValue.FromString("3000000000"),
            TsValue.FromInt32(int.MaxValue),
        ];
        foreach (var length in huge)
        {
            var refused = Assert.ThrowsAny<Exception>(() => VmEngine.ArrayFromLength(length, "Array-like"));
            Assert.Contains("Array-like length exceeds the supported range", TypeSharpScriptMessage(refused));
        }
        Assert.Equal(Array.MaxLength, VmEngine.ArrayFromLength(TsValue.FromInt32(Array.MaxLength)));
        Assert.Equal(0, VmEngine.ArrayFromLength(TsValue.FromFloat64(double.NegativeInfinity)));
        Assert.Equal(0, VmEngine.ArrayFromLength(TsValue.FromInt64(long.MinValue)));
    }

    // The compiler only spreads into a fresh literal, but an image may name the source as the target.
    [Fact]
    public void SpreadingAnArrayIntoItselfAppendsTheElementsItHadAtTheStart()
    {
        var vm = new VmEngine(new VMRuntimeLimits { MaximumMemoryBytes = 100_000, MaximumInstructions = 10_000 });
        using var context = vm.CreateContext();
        var array = vm.Heap.AllocateArray(0);
        for (int i = 0; i < 3; i++) array.Add(TsValue.FromInt32(i));
        var append = typeof(VmEngine).GetMethod("AppendSpread", BindingFlags.Instance | BindingFlags.NonPublic)!;
        append.Invoke(vm, [array, new TsArrayValue(array), null, context, null]);
        Assert.Equal("0,1,2,0,1,2", string.Join(",", Enumerable.Range(0, array.Count).Select(i => array.Get(i).ToString())));
    }

    // Object.keys and Object.fromEntries accept script literals, spreads and rests. An Array.from result
    // was not one of them before RT-85 and is not now, although the ledger owns it.
    [Fact]
    public async Task CopiesKeepTheirOrdinaryArrayAdmission() => Assert.Equal("a|0,1|0,1|refused", await Rt08Harness.Run<string>("""
        export function main(): string {
            const m = new Map<string, number>([['a', 1]]);
            const spread = Object.keys(Object.fromEntries([...m])).join();
            const [...rest] = 'xy'; const [head, ...tail] = [1, 2, 3];
            let other = 'admitted';
            try { Object.fromEntries(Array.from(m)); } catch (e: any) { other = 'refused'; }
            return spread + '|' + Object.keys(rest).join() + '|' + Object.keys(tail).join() + '|' + other;
        }
        """));

    private const string Subclasses = """
        class Plain extends Error {}
        class Forwarding extends Error { constructor(m: any) { super(m); } }
        class Spreading extends Error { constructor(m: any) { super(...m); } }
        """;

    // The shared array has 2^16 leaves, 131,071 characters of text.
    [Theory]
    [InlineData("new Plain(a)")]
    [InlineData("new Forwarding(a)")]
    [InlineData("new Spreading([a])")]
    public async Task AnErrorSubclassCannotExpandASharedArray(string construction)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Rt08Harness.Run<double>($$"""
            {{Subclasses}}
            export function main(): number { let a: any = [1, 1]; for (let i = 0; i < 15; i++) a = [a, a];
                try { return {{construction}}.message.length; } catch (e: any) { return 0; } }
            """, Small));
        Assert.StartsWith("Memory limit exceeded", refused.Message);
    }

    [Fact]
    public async Task AnErrorSubclassKeepsASmallArrayMessage() => Assert.Equal("1,2|1,2|1,2", await Rt08Harness.Run<string>($$"""
        {{Subclasses}}
        export function main(): string { const x: any[] = [1, [2]]; return new Plain(x).message + '|' + new Forwarding(x).message + '|' + new Spreading([x]).message; }
        """, Small));

    private static void Small(TypeSharpRuntimeBuilder builder) =>
        builder.ConfigureLimits(limits => { limits.MaximumMemoryBytes = 100_000; limits.MaximumInstructions = 5_000_000; });

    private static string TypeSharpScriptMessage(Exception exception) =>
        exception.GetType().GetProperty("Value")?.GetValue(exception) is TsObjectValue { Value: var error }
            ? error.GetField("message").ToString()! : exception.Message;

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
