using System.Buffers.Binary;
using System.Reflection;
using TypeSharp.IR;
using TypeSharp.Semantics.TypeSystem;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Xunit.Abstractions;
using VmEngine = TypeSharp.VM.Interpreter.Interpreter;
using Context = TypeSharp.VM.Interpreter.ExecutionContext;
using TypeSharp.VM.Interpreter;

namespace TypeSharp.VM.Tests;

public sealed class ArrayRangeTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("slice", false)]
    [InlineData("slice", true)]
    [InlineData("splice", false)]
    [InlineData("splice", true)]
    [InlineData("fill", false)]
    [InlineData("fill", true)]
    public void WarmBareSitePreservesManagedAndBothNativeReceivers(string verb, bool nativeFirst)
    {
        string arguments = verb switch { "splice" => "p,1,88", "fill" => "77,p,2", _ => "p" };
        string nativePrint = verb switch
        {
            "splice" => """return (r.join(",") as string) + "/" + a.join(",");""",
            "fill" => """return String(r === a) + "/" + a.join(",");""",
            _ => """return (r.join(",") as string) + "/" + a.join(",");"""
        };
        string order = nativeFirst
            ? """return native(a) + "|" + String(site(o,p)) + "|" + native(b) + "|" + trace;"""
            : """return String(site(o,p)) + "|" + native(a) + "|" + String(site(o,p)) + "|" + trace;""";
        var image = Compile($$"""
            class Owner { {{verb}}(x:any,y?:any,z?:any):string { return "managed"; } }
            function site(a:any,p:any):any { return a.{{verb}}({{arguments}}); }
            function main():string {
                let trace = "";
                const p:any = {valueOf:()=>{trace += "V"; return 1;} };
                const a:any[] = [10,20,30], b:any[] = [40,50,60];
                const o = new Owner();
                const native = (a:any[]):string => { const r:any=site(a,p); {{nativePrint}} };
                {{order}}
            }
            """);
        Assert.Equal((Opcodes.CallVirt, verb, verb == "slice" ? 2 : 4), Assert.Single(ReadRanges(image, "site")));
        (string first, string second) = verb switch
        {
            "slice" => ("20,30/10,20,30", "50,60/40,50,60"),
            "splice" => ("20/10,88,30", "50/40,88,60"),
            _ => ("true/10,77,30", "true/40,77,60")
        };
        Assert.Equal(nativeFirst ? $"{first}|managed|{second}|VV" : $"managed|{first}|managed|V",
            Text(new VmEngine().Execute(image, "main")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OperandArityAndExactResultShapeSurviveSerialization(bool erased)
    {
        string receiver = erased ? "any" : "any[]";
        var image = RoundTrip(Compile($$"""
            function emptySlice(a:{{receiver}}):any {return a.slice();}
            function emptySplice(a:{{receiver}}):any {return a.splice();}
            function emptyFill(a:{{receiver}}):any {return a.fill();}
            function slice(a:{{receiver}}, p:any, q:any):any {return a.slice(p,q);}
            function splice(a:{{receiver}}, p:any, q:any):any {return a.splice(p,q,44);}
            function fill(a:{{receiver}}, p:any, q:any):any {return a.fill(99,p,q);}
            """));
        foreach (var (name, member, args) in new[] { ("emptySlice", "slice", 1), ("emptySplice", "splice", 1),
                     ("emptyFill", "fill", 1), ("slice", "slice", 3), ("splice", "splice", 4), ("fill", "fill", 4) })
            Assert.Equal((erased ? Opcodes.CallVirt : Opcodes.Call, erased ? member : $"Array::{member}", args),
                Assert.Single(ReadRanges(image, name)));

        var vm = new VmEngine();
        var a = new TsArrayValue(new TsArray());
        a.Value.Add(TsValue.FromInt32(10));
        a.Value.SetHole(1);
        a.Value.Add(TsValue.Void);
        a.Value.Add(TsValue.FromInt32(40));
        var s = Arr(vm.Execute(image, "emptySlice", [a]));
        Assert.NotSame(s, a.Value);
        Assert.Equal(4, s.Count);
        Assert.True(s.IsHole(1));
        Assert.False(s.IsHole(2));
        Assert.Same(TsValue.Void, s.Get(2));
        Assert.Equal(0, Arr(vm.Execute(image, "emptySplice", [a])).Count);
        Assert.Equal(4, a.Value.Count);
        var removed = Arr(vm.Execute(image, "splice", [a, TsValue.FromInt32(1), TsValue.Void]));
        Assert.Equal(0, removed.Count);
        Assert.Equal(5, a.Value.Count);
        Assert.True(a.Value.IsHole(2));
        Assert.False(a.Value.IsHole(3));
        Assert.Same(a, vm.Execute(image, "emptyFill", [a]));
        Assert.Equal(5, a.Value.Count);
        for (int i = 0; i < a.Value.Count; i++)
        {
            Assert.False(a.Value.IsHole(i));
            Assert.Same(TsValue.Void, a.Value.Get(i));
        }
    }

    [Fact]
    public void NumericEdgesRetainDecimalPrecisionAndOwnersStaySeparate()
    {
        var image = Compile("""
            class Owner {
                slice(x:number):string { return "S" + String(x); }
                fill(x:number):string { return "F" + String(x); }
                splice(x:number):string { return "P" + String(x); }
            }
            function owners():string {
                const o = new Owner(), a = new Uint8Array(3);
                a.fill(12);
                return o.slice(0) + o.splice(1) + o.fill(2) + "|" + "abc".slice(1,2) + "|" + String(a.slice(1).at(0));
            }
            function slice(a:ReadonlyArray<any>,p:any,q:any):any {return a.slice(p,q);}
            function splice(a:any[],p:any,q:any):any {return a.splice(p,q);}
            function fill(a:any[],p:any,q:any):any {return a.fill(7,p,q);}
            """);
        var vm = new VmEngine();
        Assert.Equal("S0P1F2|b|12", Text(vm.Execute(image, "owners")));
        var a = Dense(4);
        TsValue min = TsValue.FromFloat64(double.NegativeInfinity), max = TsValue.FromFloat64(double.PositiveInfinity);
        TsValue nan = TsValue.FromFloat64(double.NaN), minusZero = TsValue.FromFloat64(-0.0);
        TsValue precise = TsValue.FromDecimal(1.9999999999999999999999999999m);
        Assert.Equal(new[] { 1, 2, 3 }, Items(vm.Execute(image, "slice", [a, precise, max])));
        Assert.Equal(new[] { 0, 1, 2, 3 }, Items(vm.Execute(image, "slice", [a, nan, TsValue.Void])));
        Assert.Empty(Items(vm.Execute(image, "slice", [a, min, minusZero])));
        Assert.Empty(Items(vm.Execute(image, "splice", [a, minusZero, min])));
        Assert.Equal(new[] { 1 }, Items(vm.Execute(image, "splice", [a, precise, precise])));
        Assert.Same(a, vm.Execute(image, "fill", [a, TsValue.FromInt32(-2), max]));
        Assert.Equal(new[] { 0, 7, 7 }, Items(a));
    }

    [Theory]
    [InlineData("a.slice(bad,later)", "")]
    [InlineData("a.slice(first,bad)", "F")]
    [InlineData("a.splice(bad,later,99)", "")]
    [InlineData("a.splice(first,bad,99)", "F")]
    [InlineData("a.fill(99,bad,later)", "")]
    [InlineData("a.fill(99,first,bad)", "F")]
    public void BigIntBoundsThrowAndNeverCallLaterHook(string expression, string preceding)
    {
        var image = Compile($$"""
            function run(bad:any):string {
                const a:any = [10,20,30];
                let trace="";
                const first:any={valueOf:()=>{trace+="F";return 0;} };
                const later:any={valueOf:()=>{trace+="L";return 2;} };
                try { {{expression}}; } catch(e) {trace+=(e as any).name;}
                return trace + ":" + (a.join(",") as string);
            }
            function hook():any { return { valueOf:()=>1n, toString:()=>{throw "wrong";} }; }
            """);
        var vm = new VmEngine();
        using var ctx = vm.CreateContext();
        Assert.Equal(preceding + "TypeError:10,20,30", Text(vm.Execute(image, "run", [TsValue.FromBigInt(1)], ctx)));
        var hook = vm.Execute(image, "hook", [], ctx);
        Assert.Equal(preceding + "TypeError:10,20,30", Text(vm.Execute(image, "run", [hook!], ctx)));
    }

    [Fact]
    public void ArgumentsEvaluateBeforeBoundsAndAbruptHookKeepsOnlyCallbackEffects()
    {
        var image = Compile("""
            function main():string {
              const a:any[]=[10,20,30];
              let trace="";
              const begin=():any=>{ trace+="A"; return {valueOf:()=>{trace+="V"; a[0]=41; return {}; },
                  toString:()=>{trace+="S"; return "1"; }}; };
              const end=():any=>{ trace+="B"; return {valueOf:()=>{trace+="E";a.push(90);throw "stop"; }}; };
              const value=():any=>{ trace+="C"; return {valueOf:()=>{trace+="wrong";return 2; }}; };
              try { a.splice(begin(),end(),value()); } catch(e) {trace+=String(e);}
              return trace + "|" + a.join(",");
            }
            """);
        Assert.Equal("ABCVSEstop|41,20,30,90", Text(new VmEngine().Execute(image, "main")));
    }

    [Fact]
    public void FrozenRawStillConvertsBeforeWriteAndEmptyFillDoesNotWrite()
    {
        var image = Compile("""
            function tag(a:any):any {return a.raw;}
            function main():string {
                const a:any=tag`x`;
                let t="";
                const p:any={valueOf:()=>{t+="V";return 0;} };
                const s:any=a.slice(p,p);
                const f:any=a.fill(9,p,p);
                try { a.splice(); } catch(e) {t+=(e as any).name;}
                try { a.fill(9,p,1); } catch(e) {t+=(e as any).name;}
                return String(s.length) + "|" + String(a === f) + "|" + (a.join(",") as string) + "|" + t;
            }
            """);
        Assert.Equal("0|true|x|VVVVTypeErrorVTypeError", Text(new VmEngine().Execute(image, "main")));
    }

    [Fact]
    public void NestedCoercionReadsLiveSlotsAndNeverConvertsItems()
    {
        var image = Compile("""
            function main():string {
                const a:any[]=[10,20,30], other:any[]=[1,2];
                let t="";
                const v:any={valueOf:()=>{t+="unexpected";return 0;} };
                const begin:any={valueOf:()=>{t+="S";a.push(other.splice(0,1)[0]);return 1;} };
                const end:any={valueOf:()=>{t+="E";a.pop();a.pop();return 99;}};
                const f:any=a.fill(v,begin,end);
                const s:any[]=a.slice(2,99);
                const r:any[]=a.splice(0,1,v);
                return t + ":" + String(a===f) + ":" + String(a.length) + ":" + String(a[0]===v) + ":"
                    + String(s[0]===v) + ":" + other.join(",") + ":" + r.join(",");
            }
            """);
        Assert.Equal("SE:true:3:true:true:2:10", Text(new VmEngine().Execute(image, "main")));
    }

    [Theory]
    [InlineData("slice")]
    [InlineData("splice")]
    [InlineData("fill")]
    public void HandAuthoredQualifiedVirtualAndCallableRoutesStayLegacy(string verb)
    {
        string target = $"Array::{verb}";
        var ir = new ModuleIR("legacyRange");
        foreach (var (name, op) in new[] { ("direct", Opcode.Call), ("qualified", Opcode.CallVirt),
                     ("callable", Opcode.CallDynamic) })
        {
            var f = new FunctionIR(name, TsType.Any, [new TypeSharp.IR.ParameterInfo("receiver",TsType.Any),
                new TypeSharp.IR.ParameterInfo("bound",TsType.Any)]);
            var code = f.CreateBlock().Instructions;
            if (op == Opcode.CallDynamic) code.Add(new Instruction(Opcode.LoadFunc, operandObject: target));
            code.Add(new Instruction(Opcode.LoadArg,0));
            if (verb == "fill") code.Add(new Instruction(Opcode.LoadConst_I32,77));
            code.Add(new Instruction(Opcode.LoadArg,1));
            code.Add(new Instruction(Opcode.LoadConst_I32,1));
            if (verb == "splice") code.Add(new Instruction(Opcode.LoadConst_I32,88));
            int argc = verb == "slice" ? 3 : 4;
            code.Add(op == Opcode.CallDynamic ? new Instruction(op,argc) : new Instruction(op,operand1:argc,operandObject:target));
            code.Add(new Instruction(Opcode.Return));
            ir.AddFunction(f);
        }
        var image = RoundTrip(BytecodeCompiler.Compile(ir));
        int calls = 0;
        var vm = new VmEngine();
        var hook = MakeHook(vm, () => { calls++; return TsValue.FromInt32(1); });
        foreach (string route in new[] {"qualified","callable","direct"})
        {
            var a = Dense(3);
            bool contextual = route == "direct";
            var r = vm.Execute(image,route,[a,hook]);
            Assert.Equal(contextual ? 1 : 0,calls);
            int[] expected = verb switch
            {
                "slice" => contextual ? [] : [0],
                "splice" => contextual ? [1] : [0],
                _ => contextual ? [0,1,2] : [77,1,2]
            };
            Assert.Equal(expected,Items(r));
            Assert.Equal(verb == "splice" ? contextual ? new[] {0,88,2} : new[] {88,1,2}
                : verb == "fill" ? expected : new[] {0,1,2}, Items(a));
            Assert.Equal(verb == "fill", ReferenceEquals(a,r));
        }
    }

    [Fact]
    public void RawWrongBrandRemainsOnLegacyBuiltinFailure()
    {
        var image = Compile("function run(a:any[]):any {return a.slice(0,1);}");
        Assert.Equal((Opcodes.Call, "Array::slice", 3), Assert.Single(ReadRanges(image, "run")));
        Assert.Equal("Receiver is not an array, got number:int32", Assert.Throws<InvalidOperationException>(() =>
            new VmEngine().Execute(image, "run", [TsValue.FromInt32(42)])).Message);
    }

    [Fact]
    public void DenseDeleteChargesInRangeBitmapBeforeChangingPrefix()
    {
        var image = Compile("function run(a:any,p:any):any{return a.splice(p,1);}");
        var (low, ctxLow, lowArray, lowHook) = Case(4711);
        using (ctxLow)
        {
            MemoryFailure(() => low.Execute(image,"run", [lowArray,lowHook],ctxLow));
            Assert.Equal(511, lowArray.Value.Count);
            Assert.False(lowArray.Value.IsHole(510));
            Assert.Equal(510, Int(lowArray.Value.Get(510)));
            Assert.Equal(104, ctxLow.Heap.LogicalBytes);
        }
        var (high, ctxHigh, highArray, highHook) = Case(4712);
        using (ctxHigh)
        {
            Assert.Equal(new[] {510}, Items(high.Execute(image,"run",[highArray,highHook],ctxHigh)));
            Assert.Equal(511, highArray.Value.Count);
            Assert.True(highArray.Value.IsHole(510));
            Assert.Equal(616, ctxHigh.Heap.LogicalBytes);
            output.WriteLine("Dense delete: 4711 rejects at count 511 / slot 510 present / retained 104; 4712 succeeds at count 511 / slot 510 absent / retained 616.");
        }

        static (VmEngine,Context,TsArrayValue,TsObjectValue) Case(long memory)
        {
            var vm = NewVm(memory: memory);
            var ctx = vm.CreateContext();
            var array = Dense(512);
            var hook = MakeHook(vm, () => { array.Value.RemoveLast(); return TsValue.FromInt32(510); });
            return (vm,ctx,array,hook);
        }
    }

    [Fact]
    public void HeldCapacityGapRequiresBudgetAndPublishesHolesWhenAllowed()
    {
        var image = Compile("function run(a:any[],p:any):any{return a.fill(7,p,512);}");
        var (denied, a, hook) = Case(500);
        BudgetFailure(() => denied.Execute(image,"run",[a,hook]));
        Assert.Equal(1,a.Value.Count);
        Assert.Equal(512,a.Value.Capacity);
        Assert.Equal(0,Int(a.Value.Get(0)));
        var (allowed, b, okHook) = Case(2000);
        using var ctx = allowed.CreateContext();
        Assert.Same(b, allowed.Execute(image,"run",[b,okHook],ctx));
        Assert.Equal(512,b.Value.Count);
        Assert.Equal(512,ctx.Heap.LogicalBytes);
        Assert.InRange(ctx.InstructionCount, 1024, 1060);
        output.WriteLine($"Held-capacity gap: 500 rejects at count 1 / capacity 512; 2000 succeeds at count 512 / capacity 512 / holes 1..510 / used {ctx.InstructionCount} / retained {ctx.Heap.LogicalBytes}.");
        Assert.All(Enumerable.Range(1,510), i => Assert.True(b.Value.IsHole(i)));
        Assert.Equal(7,Int(b.Value.Get(511)));

        static (VmEngine,TsArrayValue,TsObjectValue) Case(long budget)
        {
            var vm = NewVm(instructions: budget);
            var a = Dense(512);
            return (vm,a,MakeHook(vm, () =>
            {
                while (a.Value.Count > 1) a.Value.RemoveLast();
                return TsValue.FromInt32(511);
            }));
        }
    }

    [Fact]
    public void CallbackGrownTailTrimsAtomicallyAndClearsDeadReferences()
    {
        var image = Compile("""
            function trim(a:any[],p:any):any{return a.splice(p,0);}
            function extend(a:any[],p:any):any{return a.splice(p,0);}
            """);
        var (low,a,hook) = Case(512);
        BudgetFailure(() => low.Execute(image,"trim",[a,hook]));
        Assert.Equal(1024,a.Value.Count);
        Assert.Equal(99,Int(a.Value.Get(1023)));
        Assert.Equal(0,Int(a.Value.Get(0)));
        var (allow,b,okHook) = Case(5_000);
        using var ctx = allow.CreateContext();
        Assert.Empty(Items(allow.Execute(image,"trim",[b,okHook],ctx)));
        Assert.Equal(new[] {0,1,2,3},Items(b));
        Assert.Equal(1024,b.Value.Capacity);
        Assert.InRange(ctx.InstructionCount,1020,1056);
        output.WriteLine($"Tail trim: 512 rejects at count 1024 with slot 1023=99; 5000 succeeds at count 4 / capacity 1024 / used {ctx.InstructionCount}.");
        var storage = (TsValue[])typeof(TsArray).GetField("_elements",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(b.Value)!;
        Assert.All(storage.Skip(4), e => Assert.Null(e));
        var shrink = MakeHook(allow, () =>
        {
            b.Value.RemoveLast();
            b.Value.RemoveLast();
            return TsValue.FromInt32(0);
        });
        Assert.Empty(Items(allow.Execute(image,"extend",[b,shrink],ctx)));
        Assert.Equal(4,b.Value.Count);
        Assert.True(b.Value.IsHole(2));
        Assert.True(b.Value.IsHole(3));

        static (VmEngine,TsArrayValue,TsObjectValue) Case(long budget)
        {
            var vm = NewVm(instructions: budget);
            var a = Dense(4,1024);
            return (vm,a,MakeHook(vm, () =>
            {
                while (a.Value.Count < 1024) a.Value.Add(TsValue.FromInt32(99));
                return TsValue.FromInt32(0);
            }));
        }
    }

    [Fact]
    public void SparseReplacementChecksBothStagedBuffersAndChargesBothCopies()
    {
        var image = Compile("function run(a:any,p:any):any{return a.splice(512,0,p);}");
        foreach (var (instructions,memory,expectMemory) in new[] {(10_000L,9_887L,true),(3_000L,14_000L,false)})
        {
            var vm = NewVm(instructions,memory);
            using var ctx = vm.CreateContext();
            var a = Sparse(512);
            Action execute = () => vm.Execute(image,"run",[a,TsValue.FromInt32(777)],ctx);
            if (expectMemory) MemoryFailure(execute); else BudgetFailure(execute);
            Assert.Equal(512,a.Value.Count);
            Assert.Equal(512,a.Value.Capacity);
            Assert.True(a.Value.IsHole(5));
            Assert.Equal(511,Int(a.Value.Get(511)));
            Assert.Equal(96,ctx.Heap.LogicalBytes);
        }
        // RT-85: one byte short of the double, splice now grows by an eighth, as push does: 576 slots.
        var tight = NewVm(10_000,13_919);
        using var near = tight.CreateContext();
        var c = Sparse(512);
        Assert.Empty(Items(tight.Execute(image,"run",[c,TsValue.FromInt32(777)],near)));
        Assert.Equal(576,c.Value.Capacity);
        Assert.Equal(96 + 9 * 576,near.Heap.LogicalBytes);
        var allowed = NewVm(10_000,13_920);
        using var ok = allowed.CreateContext();
        var b = Sparse(512);
        Assert.Empty(Items(allowed.Execute(image,"run",[b,TsValue.FromInt32(777)],ok)));
        Assert.Equal(513,b.Value.Count);
        Assert.Equal(1024,b.Value.Capacity);
        Assert.True(b.Value.IsHole(5));
        Assert.Equal(777,Int(b.Value.Get(512)));
        Assert.Equal(9_312,ok.Heap.LogicalBytes);
        Assert.InRange(ok.InstructionCount,3_073,3_106);
        output.WriteLine($"Sparse overlap: 9887 memory or 3000 steps rejects with count/capacity 512 and retained 96; 13920 succeeds with count 513 / capacity 1024 / retained {ok.Heap.LogicalBytes} / used {ok.InstructionCount}.");
    }

    [Fact]
    public void HeapOnlyCreditsTrackedSameEpochStorageAndChargesEachResultOnce()
    {
        var image = Compile("""
            function grow(a:any[],p:any):any{return a.splice(p,0,777);}
            function reuse(a:any[]):any{return a.fill(11,0,1);}
            function copy(a:any[]):any{return a.slice(0,6);}
            """);
        var vm = NewVm();
        using var ctx = vm.CreateContext();
        var a = Dense(512, backing: ctx.Heap.AllocateArray(512));
        a.Value.DeleteAt(5); // RT-85: the bitmap of an owned array is paid when it is created.
        Assert.Equal(4160 + 512,ctx.Heap.LogicalBytes);
        vm.Execute(image,"grow",[a,TsValue.FromInt32(512)],ctx);
        Assert.Equal(9376,ctx.Heap.LogicalBytes);
        Assert.Equal(2,ctx.Heap.ArraysCreated); // initial plus removed empty array
        Assert.Same(a,vm.Execute(image,"reuse",[a],ctx));
        Assert.Same(a,vm.Execute(image,"reuse",[a],ctx));
        Assert.Equal(9376,ctx.Heap.LogicalBytes);
        var copy = Arr(vm.Execute(image,"copy",[a],ctx));
        Assert.True(copy.IsHole(5));
        Assert.Equal(9376 + 96 + 48 + 6,ctx.Heap.LogicalBytes);
        while (a.Value.Count < 1024) a.Value.Add(TsValue.Void);
        vm.Execute(image,"grow",[a,TsValue.FromInt32(1024)],ctx);
        Assert.Equal(9376 + 150 + 96 + 9216,ctx.Heap.LogicalBytes);
        Assert.Equal(4,ctx.Heap.ArraysCreated);
        using var next = vm.CreateContext();
        Assert.Equal(0,next.Heap.LogicalBytes);
        while (a.Value.Count < 2048) a.Value.Add(TsValue.Void);
        vm.Execute(image,"grow",[a,TsValue.FromInt32(2048)],next);
        Assert.Equal(96 + (8 + 1) * 4096,next.Heap.LogicalBytes); // no stale credit after reset
        output.WriteLine($"Retained accounting: 4672 -> 9376 -> 9376 -> 9526 -> 18838; reset and growth -> {next.Heap.LogicalBytes}.");
    }

    [Fact]
    public void EmptyRangesDoNoSlotWorkAndKnownResultBudgetRejectsBeforeAllocation()
    {
        var image = Compile("""
            function emptyFill(a:any[]):any{return a.fill(9,0,0);}
            function emptySlice(a:any[]):any{return a.slice(0,0);}
            function scan(a:any[]):any{return a.slice();}
            function remove(a:any[]):any{return a.splice(0);}
            """);
        var vm = NewVm(instructions:32);
        foreach (var entry in new[] { "scan", "remove" })
        {
            using var low = vm.CreateContext();
            var a = Dense(512);
            Assert.Same(a,vm.Execute(image,"emptyFill",[a],low));
            Assert.Equal(0,low.Heap.ArraysCreated);
            Assert.Empty(Items(vm.Execute(image,"emptySlice",[a],low)));
            Assert.Equal(1,low.Heap.ArraysCreated);
            Assert.Equal(96,low.Heap.LogicalBytes);
            BudgetFailure(() => vm.Execute(image,entry,[a],low));
            Assert.Equal(1,low.Heap.ArraysCreated);
            Assert.Equal(96,low.Heap.LogicalBytes);
            Assert.Equal(512,a.Value.Count);
            Assert.Equal(511,Int(a.Value.Get(511)));
            output.WriteLine($"{entry}: 32 steps permits empty fill/slice (only one retained array at 96 bytes), then rejects before allocating; count remains 512.");
        }
    }

    [Fact]
    public void CancellationTriggeredInBoundHookCannotRunSecondHookOrWrite()
    {
        var image = Compile("function run(a:any[],p:any,q:any):any {return a.fill(9,p,q);}");
        var vm = NewVm();
        using var ctx = vm.CreateContext();
        var source = (CancellationTokenSource)typeof(Context).GetField("_cts", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(ctx)!;
        var a = Dense(512);
        var hook = MakeHook(vm, () =>
        {
            a.Value.Set(0,TsValue.FromInt32(444));
            source.Cancel();
            return TsValue.FromInt32(0);
        });
        var end = MakeHook(vm, () => throw new Exception("later hook executed"), "later");
        Assert.Throws<OperationCanceledException>(() => vm.Execute(image,"run",[a,hook,end],ctx));
        Assert.Equal(512,a.Value.Count);
        Assert.Equal(444,Int(a.Value.Get(0)));
        Assert.Equal(1,Int(a.Value.Get(1)));
        Assert.Equal(0,ctx.Heap.ArraysCreated);
    }

    private static VmEngine NewVm(long instructions = 50_000, long memory = 128_000) =>
        new(new VMRuntimeLimits { MaximumInstructions = instructions, MaximumMemoryBytes = memory });

    private static TsObjectValue MakeHook(VmEngine vm, Func<TsValue> func, string name = "before")
    {
        vm.RegisterHostFunction(name, (_,_) => func());
        var obj = new TsObject("Object");
        obj.SetField("valueOf", new TsFunctionValue(name));
        return new TsObjectValue(obj);
    }

    private static TsArrayValue Dense(int count, int capacity = 0, TsArray? backing = null)
    {
        var a = backing ?? new TsArray(Math.Max(count,capacity));
        for (int i = 0; i < count; i++) a.Add(TsValue.FromInt32(i));
        return new(a);
    }

    private static TsArrayValue Sparse(int count)
    {
        var a = Dense(count);
        a.Value.DeleteAt(5);
        return a;
    }

    private static TsArray Arr(TsValue? value) => Assert.IsType<TsArrayValue>(value).Value;
    private static int Int(TsValue? value) => Assert.IsType<TsInt32Value>(value).Value;
    private static string Text(TsValue? value) => Assert.IsType<TsStringValue>(value).Value;
    private static int[] Items(TsValue? value) { var a = Arr(value); return Enumerable.Range(0,a.Count).Select(i=>Int(a.Get(i))).ToArray(); }
    private static void BudgetFailure(Action execute) =>
        Assert.Equal("Execution limit exceeded", Assert.Throws<InvalidOperationException>(execute).Message);
    private static void MemoryFailure(Action execute) =>
        Assert.Equal("Memory limit exceeded while processing Array range", Assert.Throws<InvalidOperationException>(execute).Message);

    private static BytecodeModule Compile(string source)
    {
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(source).Tokenize());
        var binder = new TypeSharp.Semantics.Binder.Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var image = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(image);
        return image;
    }

    private static BytecodeModule RoundTrip(BytecodeModule image)
    {
        using var bytes = new MemoryStream();
        BytecodeSerializer.Serialize(bytes,image);
        bytes.Position = 0;
        var restored = BytecodeSerializer.Deserialize(bytes);
        BytecodeVerifier.Verify(restored);
        Assert.Equal(bytes.Length,bytes.Position);
        return restored;
    }

    private static IEnumerable<(byte,string,int)> ReadRanges(BytecodeModule image,string name)
    {
        var f = image.Functions[image.FunctionIndex[name]];
        byte[] code = f.Instructions;
        for (int i = 0; i < code.Length; i += OpcodeFormats.InstructionSize(code[i]))
        {
            byte op = code[i];
            if (op is not (Opcodes.Call or Opcodes.CallVirt)) continue;
            string target = f.StringConstants[BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(i + 1))];
            if (target is "slice" or "splice" or "fill" or "Array::slice" or "Array::splice" or "Array::fill")
                yield return (op,target,BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(i + 5)));
        }
    }
}
