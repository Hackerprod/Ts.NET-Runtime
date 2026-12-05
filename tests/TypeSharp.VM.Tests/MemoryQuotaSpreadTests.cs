using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.VM.Tests;

// RT-85: Array.from, spread, rest and the copies for...of makes.
public sealed partial class MemoryQuotaMaterializationTests
{
    private const string Like = "const o:any={length:50000}; ";

    [Theory]
    [InlineData("return Array.from(o).length;")]
    [InlineData("return Array.from(o, (v:any,i:number):number=>i).length;")]
    [InlineData("return Array.from(o, String).length;")]
    [InlineData("const n:any=null; return Array.from(o, n).length;")]
    [InlineData("return Array.from(o, K).length;")]
    [InlineData("return [...o].length;")]
    [InlineData("return Math.max(...o);")]
    [InlineData("return count(...o);")]
    [InlineData("return Array.of(...o).length;")]
    [InlineData("return new Derived(o).n;")]
    [InlineData("const [x, ...r] = o; return r.length;")]
    [InlineData("let n=0; for(const v of o) { n++; break; } return n;")]
    public void AnArrayLikeLongerThanTheQuotaIsRefused(string body) =>
        Refused($$"""
            class K {}
            class Base { n:number=0; constructor(...a:any[]) { this.n=a.length; } }
            class Derived extends Base { constructor(o:any) { super(...o); } }
            function count(...r:any[]):number { return r.length; }
            function main():any { {{Like}}{{body}} }
            """);

    [Theory]
    [InlineData("return Array.from(o).length;")]
    [InlineData("return Array.from(o, (v:any,i:number):number=>i).length;")]
    [InlineData("return [...o].length;")]
    [InlineData("const [x, ...r] = o; return r.length;")]
    [InlineData("for(const v of o) { break; } return 0;")]
    public void AnArrayLikeIsRefusedBeforeAnyOfItIsBuilt(string body)
    {
        var image = Compile($"function main(o:any):any {{ {body} }}");
        var like = Fields(("length", TsValue.FromInt32(50_000)));
        var vm = NewVm();
        Assert.Throws<InvalidOperationException>(() => vm.Execute(image, "main", [like])); // warm up
        long before = GC.GetAllocatedBytesForCurrentThread();
        Refusal(() => vm.Execute(image, "main", [like]));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000);
    }

    [Theory]
    [InlineData("return Array.from(a).length;")]
    [InlineData("return [...a].length;")]
    [InlineData("const [x, ...r] = a; return r.length;")]
    [InlineData("const s:any=a; for(const v of s) { break; } return 0;")]
    [InlineData("return Math.max(...a);")]
    public void ACopyOfALargeArrayIsRefusedBeforeItIsBuilt(string body)
    {
        var image = Compile($"function main(a:any[]):any {{ {body} }}");
        var source = Numbers(20_000);
        var vm = NewVm();
        Assert.Throws<InvalidOperationException>(() => vm.Execute(image, "main", [source])); // warm up
        long before = GC.GetAllocatedBytesForCurrentThread();
        Refusal(() => vm.Execute(image, "main", [source]));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000);
    }

    [Fact]
    public void ARestParameterIsRefusedBeforeItIsBuilt()
    {
        var image = Compile("function main(...r:any[]):any { return r.length; }");
        var args = Enumerable.Range(0, 20_000).Select(TsValue.FromInt32).ToArray();
        var vm = NewVm();
        Assert.Throws<InvalidOperationException>(() => vm.Execute(image, "main", args)); // warm up
        long before = GC.GetAllocatedBytesForCurrentThread();
        Refusal(() => vm.Execute(image, "main", args));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000);
    }

    [Theory]
    [InlineData("let a:any[]=[1]; for(let i=0;i<15;i++) a=[...a,...a]; return a.length;")]
    [InlineData("const a:any[]=[]; for(let i=0;i<1000;i++) a.push(i); const keep:any[]=[]; for(let i=0;i<50;i++) keep.push(Array.from(a)); return keep.length;")]
    [InlineData("const a:any[]=[]; for(let i=0;i<1000;i++) a.push(i); const keep:any[]=[]; for(let i=0;i<50;i++) keep.push([...a]); return keep.length;")]
    [InlineData("const s=\"x\".repeat(1000); const keep:any[]=[]; for(let i=0;i<10;i++) keep.push([...s]); return keep.length;")]
    [InlineData("const s=\"x\".repeat(1000); const keep:any[]=[]; for(let i=0;i<10;i++) keep.push(Array.from(s)); return keep.length;")]
    [InlineData("const m=new Map<number,number>(); for(let i=0;i<200;i++) m.set(i,i); const keep:any[]=[]; for(let i=0;i<20;i++) keep.push([...m]); return keep.length;")]
    [InlineData("const m=new Map<number,number>(); for(let i=0;i<200;i++) m.set(i,i); const keep:any[]=[]; for(let i=0;i<20;i++) keep.push(Array.from(m,(e:any):any=>e)); return keep.length;")]
    [InlineData("const s=new Set<number>(); for(let i=0;i<1000;i++) s.add(i); const keep:any[]=[]; for(let i=0;i<50;i++) keep.push(Array.from(s)); return keep.length;")]
    [InlineData("const a:any[]=[1]; return Array.from(a,(v:number):number=>{ if(a.length<40000) a.push(v); return v; }).length;")]
    [InlineData("const s=new Set<number>(); s.add(0); return Array.from(s,(v:number):string=>{ if(s.size<2000) s.add(v+1); return [...\"abcdefgh\"][0]; }).length;")]
    public void RepeatedAndLiveCopiesAddUpToARefusal(string body) => Refused($"function main():any {{ {body} }}");

    [Theory]
    [InlineData("return [...gen(50000)].length;")]
    [InlineData("return Array.from(gen(50000)).length;")]
    [InlineData("return Array.from(gen(50000),(v:number):number=>v).length;")]
    [InlineData("const [x, ...r] = gen(50000); return r.length;")]
    [InlineData("return count(...gen(50000));")]
    public void ADrainedGeneratorIsRefusedAtTheQuota(string body) =>
        Refused($$"""
            function* gen(n:number):any { for(let i=0;i<n;i++) yield i; }
            function count(...r:any[]):number { return r.length; }
            function main():any { {{body}} }
            """);

    [Theory]
    [InlineData("return Array.from(o).length;")]
    [InlineData("return [...o].length;")]
    [InlineData("const [x, ...r] = o; return r.length;")]
    [InlineData("for(const v of o) { break; } return 0;")]
    [InlineData("return Array.from(o, K).length;")]
    public void AnArrayLikeCostsItsLengthInInstructions(string body)
    {
        var image = Compile($"class K {{}} function main():any {{ {Like}{body} }}");
        var vm = NewVm(memory: 4_000_000, instructions: 1000);
        Assert.Equal("Execution limit exceeded", Assert.Throws<InvalidOperationException>(() => vm.Execute(image, "main")).Message);
    }

    // The copy only has to fit: 200 loops that leave at once copy 1.6 MB through a 100,000 byte quota.
    [Fact]
    public void ForOfOverANativeCollectionIsNeitherChargedNorDebitedPerCopiedElement()
    {
        var image = Compile("""
            function first(a:any):any { for(const v of a) { return v; } return -1; }
            function main(a:any):any { let t=0; for(let i=0;i<200;i++) t+=first(a)+1; return t; }
            """);
        var vm = NewVm();
        var context = vm.CreateContext();
        Assert.Equal(200, Number(vm.Execute(image, "main", [Numbers(1000)], context)));
        Assert.InRange(context.InstructionCount, 1, 20_000);
        Assert.Equal(0, context.Heap.LogicalBytes);
    }

    [Fact]
    public void AnEndlessGeneratorStopsAtTheInstructionLimit()
    {
        var image = Compile("function* gen():any { while(true) yield 1; } function main():any { return [...gen()].length; }");
        var vm = NewVm(memory: 4_000_000, instructions: 100_000);
        Assert.Equal("Execution limit exceeded", Assert.Throws<InvalidOperationException>(() => vm.Execute(image, "main")).Message);
    }

    [Theory]
    [InlineData("function main():string { try { Array.from({length:50000}); } catch(e) { return 'caught'; } return 'done'; }")]
    [InlineData("function main():string { try { const o:any={length:50000}; [...o]; } catch(e) { return 'caught'; } finally { } return 'done'; }")]
    [InlineData("async function one():Promise<number> { return 1; } async function main():Promise<string> { try { await one(); const o:any={length:50000}; const [x,...r]=o; } catch(e) { return 'caught'; } return 'done'; }")]
    [InlineData("function* gen():any { try { Array.from({length:50000}); } catch(e) { yield 'caught'; } } function main():string { try { return [...gen()].join(','); } catch(e) { return 'caught'; } }")]
    [InlineData("function main():string { const s=[2,1]; try { s.sort((x:number,y:number):number=>Array.from({length:50000}).length); } catch(e) { return 'caught'; } return 'done'; }")]
    public void ScriptCannotCatchTheMaterializationRefusal(string source) => Refused(source);

    [Theory]
    [InlineData("const a=Array.from({length:3}); return a.length+':'+String(a[0])+','+a.join('|');", "3:undefined,||")]
    [InlineData("return Array.from({length:3},(v:any,i:number):number=>i*2).join(',');", "0,2,4")]
    [InlineData("const o:any={length:2,'0':'a','1':'b'}; return Array.from(o).join()+[...o].join()+Array.from(o,String).join();", "a,ba,ba,b")]
    [InlineData("const a=[1,2]; return [0,...a,...a,3].join();", "0,1,2,1,2,3")]
    [InlineData("let a:any[]=[1,2]; a=[...a,...a]; return a.join()+'/'+Array.from(a).join();", "1,2,1,2/1,2,1,2")]
    [InlineData("return [...'a\\u{1F600}b'].length+':'+Array.from('ab').join('-');", "3:a-b")]
    [InlineData("const m=new Map<string,number>([['a',1],['b',2]]); return [...m].join(';')+'/'+Array.from(m).length+'/'+Array.from(m,(e:any):any=>e[0]).join('');", "a,1;b,2/2/ab")]
    [InlineData("const s=new Set<number>([3,4]); return [...s].join()+Array.from(s).join()+Array.from(s,(v:number):number=>v+1).join();", "3,43,44,5")]
    [InlineData("function* g():any { yield 1; yield 2; } const [...r]=g(); return r.join()+'/'+[0,...g()].join()+'/'+[...g()].join()+'/'+Array.from(g()).join();", "1,2/0,1,2/1,2/1,2")]
    [InlineData("const [x,...r]='abc'; const [...all]='de'; const a=[1,2,3]; const [y,...t]=a; return x+r.join('')+all.join('')+y+t.join('');", "abcde123")]
    [InlineData("const a=[1,2]; return Array.from(a,(v:number):number=>{ if(a.length<4) a.push(v+10); return v; }).join();", "1,2,11,12")]
    [InlineData("const a=[1,2,3]; return Array.from(a,(v:number):number=>{ a.pop(); return v; }).join();", "1,2")]
    [InlineData("let n=''; const s:any='ab'; for(const c of s) n+=c; const a:any=[1,2]; for(const v of a) n+=v; return n;", "ab12")]
    public void CopiesWithinTheQuotaKeepTheirResults(string body, string expected) =>
        Assert.Equal(expected, Run($"function main():any {{ {body} }}").Result?.ToString());

    [Theory]
    [InlineData("\"3\"", "3")]
    [InlineData("\" 2.9 \"", "2")]
    [InlineData("2.7", "2")]
    [InlineData("-5", "0")]
    [InlineData("\"-5\"", "0")]
    [InlineData("0/0", "0")]
    [InlineData("\"abc\"", "0")]
    [InlineData("true", "1")]
    [InlineData("{}", "0")]
    public void SpreadRestAndForOfReadAnArrayLikeLengthAsArrayFromDoes(string length, string expected) =>
        Assert.Equal(string.Join(",", Enumerable.Repeat(expected, 4)), Run($$"""
            function main():any {
                const o:any={length:{{length}}};
                const [...r]=o; let n=0; for(const v of o) n++;
                return `${Array.from(o).length},${[...o].length},${r.length},${n}`;
            }
            """).Result?.ToString());

    [Theory]
    [InlineData("[...o]", "Array-like")]
    [InlineData("const [...r]=o", "Array-like")]
    [InlineData("for(const v of o) {}", "Array-like")]
    [InlineData("Array.from(o)", "Array.from")]
    public void ABigIntArrayLikeLengthIsAScriptTypeError(string statement, string named) =>
        Assert.Equal($"TypeError: {named} length cannot be BigInt", Run($"function main():any {{ const o:any={{length:2n}}; try {{ {statement}; }} catch(e:any) {{ return e.name+': '+e.message; }} return 'no'; }}")
            .Result?.ToString());

    [Theory]
    [InlineData("return Array.from(source);", 64 + 8 * 100)]
    [InlineData("return [...source];", 64 + 8 * 100)]
    [InlineData("const [...r]=source; return r;", 64 + 8 * 100)]
    [InlineData("const [x,...r]=source; return r;", 64 + 8 * 99)]
    public void AKnownLengthCopyIsChargedOnce(string body, long expected)
    {
        foreach (var source in new TsValue[] { Numbers(100), Fields(("length", TsValue.FromInt32(100))) })
        {
            var (result, context) = Run($"function main(source:any):any {{ {body} }}", source);
            // A rest after the first element of a value that is not an array copies it, then the suffix.
            long copied = source is TsObjectValue && body.Contains("x,", StringComparison.Ordinal) ? 64 + 8 * 100 : 0;
            Assert.Equal(expected + copied, context.Heap.LogicalBytes);
            Assert.Equal(expected == 64 + 8 * 99 ? 99 : 100, Array(result).Count);
        }
    }

    [Fact]
    public void StringElementsAndMapEntriesAreChargedWithTheirArray()
    {
        Assert.Equal(64 + 3 * 8 + 3 * 24 + 2 * 3, Run("function main(s:any):any { return [...s]; }", TsValue.FromString("abc")).Context.Heap.LogicalBytes);
        Assert.Equal(64 + 3 * 8 + 3 * 24 + 2 * 3, Run("function main(s:any):any { return Array.from(s); }", TsValue.FromString("abc")).Context.Heap.LogicalBytes);
        var map = new TsMap();
        map.Set(TsValue.FromInt32(1), TsValue.FromInt32(2));
        map.Set(TsValue.FromInt32(3), TsValue.FromInt32(4));
        Assert.Equal(64 + 2 * 8 + 2 * 80, Run("function main(m:any):any { return [...m]; }", new TsMapValue(map)).Context.Heap.LogicalBytes);
        Assert.Equal(64 + 2 * 8 + 2 * 80, Run("function main(m:any):any { return Array.from(m); }", new TsMapValue(map)).Context.Heap.LogicalBytes);
    }

    [Fact]
    public void ASpreadGeneratorHandsItsBufferToTheLiteral()
    {
        long Charged(int count) => Run($"function* g(n:number):any {{ for(let i=0;i<n;i++) yield i; }} function main():any {{ return [...g({count})]; }}")
            .Context.Heap.LogicalBytes;
        // Five yields grow the drained array to eight slots; the literal does not buy them again.
        Assert.Equal(8 * 8, Charged(5) - Charged(0));
    }

    private static TsObjectValue Fields(params (string Name, TsValue Value)[] fields)
    {
        var obj = new TsObject("Object");
        foreach (var (name, value) in fields) obj.SetField(name, value);
        return new TsObjectValue(obj);
    }

    private static TsArrayValue Numbers(int count)
    {
        var array = new TsArray(count);
        for (int i = 0; i < count; i++) array.Add(TsValue.FromInt32(i));
        return new TsArrayValue(array);
    }
}
