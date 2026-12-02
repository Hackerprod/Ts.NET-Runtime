using System.Text.Json;
using TypeSharp.Hosting;
using TypeSharp.Runtime.Generations;
using TypeSharp.VM.Bytecode;
using Vm = TypeSharp.VM.Interpreter.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class Uint8ArrayIngestionIntegrationTests
{
    public static IEnumerable<object[]> Sources()
    {
        yield return new object[] {
            "array",
            """
            export function main():any {
             const src:any[]=[0,2];
             src[0]={valueOf:()=>{src[1]=99; return 1;}};
             const a=new Uint8Array(src);
             src[1]=2;
             const b=new Uint8Array(2);
             const r=b.set(src);
             return [a,b,r];
            }
            """,
            "[U(2:1,2),U(2:1,99),undefined]"
        };
        yield return new object[] {
            "arrayReferences",
            """
            let trace="";
            export function main():any {
                const later:any = {valueOf:()=>{trace+="X";return 2;}};
                const a:any[] = [0,later]; a[3]=5;
                a[0] = {valueOf:()=>{trace+="A";later.valueOf=()=>{trace+="B";return 7;};a[1]=8;a[2]=9;return 3;}};
                return [new Uint8Array(a),trace];
            }
            """,
            "[U(4:3,7,0,5),\"AB\"]"
        };
        yield return new object[] {
            "control",
            """
            let trace="";
            class NativeRead {
                data:number=3;
                get length():number { trace+="G";return this.data; }
            }
            export function main():any {
                let a = new Uint8Array([1,2,3,4]);
                const rev=a.toReversed();
                const rr=a.reverse()===a;
                const z:any=new NativeRead();
                const raw=z["length"];
                const cl=new NativeRead();
                const direct=cl.length;
                const copied={...{length:7, other:3}};
                const {length,...rest}=copied;
                const m = new Map<any,any>();m.set("a",4);m.set("b",7);m.delete("a");
                const s = new Set<any>();s.add(1);s.add(2);s.delete(1);
                function* g():any {yield 42;}
                return [rev,a,rr,raw,direct,trace,length,rest.other,Number("12"),Math.abs(-8),String(3),m.get("b"),s.size,g().next().value];
            }
            """,
            "[U(4:4,3,2,1),U(4:4,3,2,1),true,undefined,3,\"G\",7,3,12,8,\"3\",7,1,42]"
        };
        yield return new object[] {
            "generator",
            """
            function* values():any {
             yield 258;
             yield -1;
            }
            export function main():any {
             const src=values();
             const c=new Uint8Array(src);
             const a=new Uint8Array([8,9]); const s=a.set(values());
             return [c,a,s];
            }
            """,
            "[U(2:2,255),U(2:8,9),undefined]"
        };
        yield return new object[] {
            "generatorAbrupt",
            """
            let trace = "";
            function* fail():any {
                trace += "A"; yield {valueOf:()=>{trace+="X";return 1;}};
                trace += "B"; throw "upstream";
            }
            function* late():any {
                trace += "C"; yield {valueOf:()=>{trace+="Z";throw "late";}};
                trace += "D"; yield 2; trace += "E"; return 7;
            }
            export function main():any {
                let first = "", second = "";
                try { new Uint8Array(fail()); } catch(e:any) { first=e; }
                const src = late();
                try { new Uint8Array(src); } catch(e:any) { second=e; }
                const a = new Uint8Array(src);
                function* ignored():any { yield 258; return 7; }
                const g = ignored();
                const dst = new Uint8Array([9]);
                const ret = dst.set(g);
                const n = g.next();
                return [first,second,trace,a,dst,ret,n.value,n.done];
            }
            """,
            "[\"upstream\",\"late\",\"ABCDEZ\",U(0:),U(1:9),undefined,258,false]"
        };
        yield return new object[] {
            "generatorOrder",
            """
            let t="";
            function* values():any {
             t+="G";
             yield {valueOf:()=>{t+="V";return 1;}};
             t+="H";
             yield 2;
             t+="I";
            }
            export function main():any { const v=new Uint8Array(values()); return [t,v]; }
            """,
            "[\"GHIV\",U(2:1,2)]"
        };
        yield return new object[] {
            "getLength",
            """
            let trace="";
            class Parent {
             get length():number { trace += "L"; return 2; }
            }
            class Source extends Parent {}
            export function main():any {
             const src=new Source(); const d=src.length;
             const directTrace=trace; trace="";
             const a=new Uint8Array([5,6,7]); const r=a.set(src,{valueOf:()=>{trace+="O";return 1;}});
             const setTrace=trace; trace="";
             const b=new Uint8Array(src);
             return [d,directTrace,setTrace,trace,a,r,b];
            }
            """,
            "[2,\"L\",\"OL\",\"L\",U(3:5,0,0),undefined,U(2:0,0)]"
        };
        yield return new object[] {
            "gettersOrder",
            """
            let trace="";
            class Source {
             get length():any {
              trace+="L";
              const result={valueOf:()=>{trace+="l";return 2;}};
              return result;
             }
            }
            class Fail { get length():number { trace+="T"; throw "stop"; } }
            export function main():any {
             const a=new Uint8Array([8,9,10]); const s=new Source();
             let errors="";
             try { a.set(s,-1); } catch(e:any) { errors+=e.name; }
             const negative=trace; trace="";
             try { a.set(s,Infinity); } catch(e:any) { errors+=","+e.name; }
             const positive=trace; trace="";
             let error="";
             try { a.set(new Fail(),Infinity); } catch(e:any) { error=e; }
             return [errors,negative,positive,error,trace,a];
            }
            """,
            "[\"RangeError,RangeError\",\"\",\"Ll\",\"stop\",\"T\",U(3:8,9,10)]"
        };
        yield return new object[] {
            "mapHooks",
            """
            let trace = "";
            class Nominal {
                label: string = "N";
                toString(): string { trace += this.label; return "well"; }
            }
            export function main():any {
                const nominal = new Nominal();
                nominal.label = "R";
                const hook:any = {valueOf:()=>{trace+="X";return 1;}};
                hook.toString=()=>{trace+="T";hook.valueOf=()=>{trace+="V";return 3;};return {};};
                const shadow:any={toString:undefined,valueOf:()=>{trace+="S";return 2;}};
                const m = new Map<any,any>();
                m.set(hook,shadow);
                m.set(nominal,1);
                return [new Uint8Array(m),trace];
            }
            """,
            "[U(2:0,0),\"TVSR\"]"
        };
        yield return new object[] {
            "mapMutation",
            """
            let t="";
            export function main():any {
             const src=new Map<any,any>();
             src.set({toString:()=>{t+="K";src.delete("b");src.set("c",{toString:()=>{t+="C";return "3";}});return "1";}}, {toString:()=>{t+="V";return "2";}});
             src.set("b",{toString:()=>{t+="B";return "4";}});
             const b=new Uint8Array(src); return [t,b,src.size];
            }
            """,
            "[\"KVB\",U(2:0,0),2]"
        };
        yield return new object[] {
            "mapNative",
            """
            let trace="";
            export function main():any {
             const src = new Map<any,any>();
             src.set({toString:()=>{trace+="K";return "2";}}, {toString:()=>{trace+="V";return "3";}});
             const a=new Uint8Array(src);
             return [a,trace];
            }
            """,
            "[U(1:0),\"KV\"]"
        };
        yield return new object[] {
            "mapThrows",
            """
            let trace = "";
            export function main():any {
               const late:any = {toString:()=>{trace+="X";return "X";}};
               const first:any = {toString:()=>{trace+="K";throw "key";}};
               const second:any = {toString:()=>{trace+="V";throw "value";}};
               const m = new Map<any,any>(); m.set(first,late); m.set(late,late);
               const n = new Map<any,any>(); n.set("first",second); n.set(late,late);
               const a:any[] = [0,late];
               a[0]={toString:()=>{trace+="A";a[1]={toString:()=>{trace+="B";throw "nested";}};return "A";}};
               const p = new Map<any,any>(); p.set(a,late);
               const nonprimitive:any={toString:()=>{trace+="M";return {};},valueOf:()=>{trace+="N";return {};}};
               const q = new Map<any,any>(); q.set(nonprimitive,late);
               let errors="";
               try { new Uint8Array(m); } catch(e:any) { errors+=e; }
               try { new Uint8Array(n); } catch(e:any) { errors+=e; }
               try { new Uint8Array(p); } catch(e:any) { errors+=e; }
               try { new Uint8Array(q); } catch(e:any) { errors+=e.name; }
               return [errors,trace];
            }
            """,
            "[\"keyvaluenestedTypeError\",\"KVABMN\"]"
        };
        yield return new object[] {
            "ownFields",
            """
            let trace="";
            class Base {
             get length():number {trace+="B";return 2;}
            }
            class S extends Base {
             get length():number {trace+="S";return 1;}
            }
            export function main():any {
             const src=new S(); const t=src.length;
             const a=new Uint8Array([7,8]); a.set(src);
             return [t,trace,a,new Uint8Array(src)];
            }
            """,
            "[1,\"SS\",U(2:0,8),U(1:0)]"
        };
        yield return new object[] {
            "plain",
            """
            let tr="";
            export function main():any {
             const src:any={length:{valueOf:()=>{tr+="L";return 2.9;}}, 0:0, 1:2};
             src[0]={valueOf:()=>{tr+="A";src[1]=99;return 258;}};
             const a=new Uint8Array([8,9,10]); const r=a.set(src,{valueOf:()=>{tr+="O";return 1;}});
             const aTrace=tr; tr=""; src[1]=2;
             const b=new Uint8Array(src);
             return [a,r,aTrace,b,tr];
            }
            """,
            "[U(3:8,2,99),undefined,\"OLA\",U(2:2,99),\"LA\"]"
        };
        yield return new object[] {
            "positional",
            """
            export function main():any {
             const a=new Uint8Array([10,20,30,20]);
             const idxs:any[]=[a.at(-1),a.at(4),a.includes(20,-2),a.indexOf(20,-2),a.lastIndexOf(20),a.lastIndexOf(20,undefined)];
             const s=a.slice(1); const v=a.subarray(1); const u=a.toReversed(); const w=a.with(-1,258);
             const f=v.fill(258,1,-1); const c=v.copyWithin(2,0,1); const r=v.reverse();
             return [idxs,s,u,w,f===v,c===v,r===v,v,a,a.byteLength];
            }
            """,
            "[[20,undefined,true,3,3,-1],U(3:20,30,20),U(4:20,30,20,10),U(4:10,20,30,2),true,true,true,U(3:20,2,20),U(4:10,20,2,20),4]"
        };
        yield return new object[] {
            "receiverLength",
            """
            let trace="";
            class Source {
             count:number=2;
             get length():number {trace+="L";return this.count;}
            }
            export function main():any {
             const src=new Source();
             const a=new Uint8Array([8,9,10]); const z=a.set(src,{valueOf:()=>{src.count=1;trace+="O";return 1;}});
             return [trace,a,z,src.count];
            }
            """,
            "[\"OL\",U(3:8,0,10),undefined,1]"
        };
        yield return new object[] {
            "setNative",
            """
            export function main():any {
             const src = new Set<any>();
             src.add({valueOf:()=>{src.delete(2); src.add(99); return 1;}});
             src.add(2);
             return new Uint8Array(src);
            }
            """,
            "U(2:1,2)"
        };
        yield return new object[] {
            "staticLength",
            """
            let t="";
            class Source { static get length():number {t+="S";return 2;} }
            export function main():any {
             const a=new Uint8Array([8,9]); a.set(new Source());
             return [t,a,new Uint8Array(new Source())];
            }
            """,
            "[\"\",U(2:8,9),U(0:)]"
        };
        yield return new object[] {
            "streaming",
            """
            let trace="";
            export function main():any {
                const target=new Uint8Array([4,5,6,7]);
                const original:any={length:3,0:{valueOf:()=>{trace+="W";return 88;}},1:{valueOf:()=>{trace+="T";throw "stop";}},2:{valueOf:()=>{trace+="X";return 3;}}};
                let failures="";
                try { target.set(original,2); } catch(e:any) { failures+=e.name; }
                try { target.set(original,1); } catch(e:any) { failures+=e; }
                const reentrant:any={length:1,0:{valueOf:()=>{trace+="R"; const a=new Uint8Array([4,7]); const b=new Uint8Array([9,9]); b.set(a);return b[1];}}};
                const ret=target.set(reentrant,2);
                const forward=new Uint8Array([1,2,3,4]);
                forward.subarray(0,3).set(forward.subarray(1));
                return [trace,failures,target,ret,forward,new Uint8Array({length:undefined,0:9}),new Uint8Array({0:8})];
            }
            """,
            "[\"WTR\",\"RangeErrorstop\",U(4:4,88,7,7),undefined,U(4:2,3,4,4),U(0:),U(0:)]"
        };
        yield return new object[] {
            "viewSet",
            """
            export function main():any {
             const a=new Uint8Array([0,1,2,3,4,5]);
             const src=a.subarray(1,4); const dst=a.subarray(2,6);
             const t=dst.set(src,0);
             let e="";
             const late:any[]=[7,8n];
             try {dst.set(late); } catch(x:any) {e=x.name;}
             return [a,src,dst,t,e];
            }
            """,
            "[U(6:0,1,7,2,3,5),U(3:1,7,2),U(4:7,2,3,5),undefined,\"TypeError\"]"
        };
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public async Task PublicHostingMatchesTheSourceAcquisitionContract(string file, string source, string expected)
    {
        using var dir = new TemporaryDirectory();
        var path = await dir.Write(file + ".ts", source);
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
        Assert.Equal(expected, Read(runtime.Invoke("main")));
    }

    [Fact]
    public async Task SameInstanceAcrossPublicInvokesUsesCurrentImageAndOriginalReceiver()
    {
        using var dir = new TemporaryDirectory();
        var path = await dir.Write("sequence.ts", """
            let trace = "";
            class Parent {
                count: number = 2;
                get length(): number { trace += "L"; return this.count; }
            }
            class Child extends Parent {}
            let saved: Child;
            export function setup(): number { saved = new Child(); saved.count = 1; return saved.count; }
            export function main(): any {
                const a = new Uint8Array([8,9,10]);
                const ret = a.set(saved, 1);
                const b = new Uint8Array(saved);
                return [trace, a, ret, b, saved.count];
            }
            """);
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(path).BuildAsync();
        Assert.Equal("1", Read(runtime.Invoke("setup")));
        Assert.Equal("""["LL",U(3:8,0,10),undefined,U(1:0),1]""", Read(runtime.Invoke("main")));
        Assert.Equal("""["LLLL",U(3:8,0,10),undefined,U(1:0),1]""", Read(runtime.Invoke("main")));
    }

    [Fact]
    public async Task IndependentlyLinkedSameNamedClassesUseTheirOwnGetter()
    {
        using var dir = new TemporaryDirectory();
        var first = await dir.Write("first.ts", """
            class Parent { get length(): number { return 1; } }
            class Child extends Parent {}
            export function first(): Uint8Array { return new Uint8Array(new Child()); }
            """);
        var second = await dir.Write("second.ts", """
            class Parent { get length(): number { return 2; } }
            class Child extends Parent {}
            export function second(): Uint8Array { return new Uint8Array(new Child()); }
            """);
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(first).AddSourceFile(second).BuildAsync();
        Assert.Equal("U(1:0)", Read(runtime.Invoke("first")));
        Assert.Equal("U(2:0,0)", Read(runtime.Invoke("second")));
    }

    [Fact]
    public async Task LinkedOrdinalsAreTranslatedAndTokensBelongToTheExactGeneration()
    {
        using var dir = new TemporaryDirectory();
        var a = await dir.Write("alpha.ts", """
            class Parent { get length(): number { return 1; } }
            class Child extends Parent {}
            export function makeAlpha(): any { return new Child(); }
            export function takeAlpha(input: any): Uint8Array { return new Uint8Array(input); }
            """);
        var b = await dir.Write("bravo.ts", """
            class Parent { get length(): number { return 2; } }
            class Child extends Parent {}
            export function makeBravo(): any { return new Child(); }
            export function takeBravo(input: any): Uint8Array { return new Uint8Array(input); }
            """);
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(a).AddSourceFile(b).BuildAsync();
        var generation = Assert.IsType<RuntimeGeneration>(runtime.ActiveGeneration);
        var second = generation.Modules.Values.Last();
        var module = second.Name == "alpha" ? "Alpha" : "Bravo";
        var expected = module == "Alpha" ? "U(1:0)" : "U(2:0,0)";
        var empty = new HashSet<string>(StringComparer.Ordinal);
        var linked = TypeSharpRuntime.CreateLinkedModule(generation, empty, empty);
        Assert.NotEqual(second.Bytecode.FunctionIndex["Parent::get:length"],
            linked.FunctionIndex["$module_" + second.Name + "_Parent::get:length"]);
        var vm = new Vm();
        var old = Assert.IsType<TsObjectValue>(vm.Execute(linked, "make" + module));
        var relinked = TypeSharpRuntime.CreateLinkedModule(generation, empty, empty);
        Assert.NotSame(linked, relinked);
        Assert.Equal(expected, Read(vm.Execute(relinked, "take" + module, [old])));

        // Even if registration objects and numeric ids are identical, a
        // separate generation is a distinct origin owner.
        var separate = new RuntimeGeneration(generation.Id, generation.Modules);
        var incompatible = TypeSharpRuntime.CreateLinkedModule(separate, empty, empty);
        Assert.Equal("U(0:)", Read(vm.Execute(incompatible, "take" + module, [old])));

        using var bytes = new MemoryStream();
        BytecodeSerializer.Serialize(bytes, linked);
        bytes.Position = 0;
        var restored = BytecodeSerializer.Deserialize(bytes);
        var fresh = Assert.IsType<TsObjectValue>(vm.Execute(restored, "make" + module));
        Assert.Equal(expected, Read(vm.Execute(restored, "take" + module, [fresh])));
        Assert.Equal("U(0:)", Read(vm.Execute(restored, "take" + module, [old])));
    }

    private static string Read(TsValue? value) => value switch
    {
        TsUint8ArrayValue bytes when bytes.ValueType == TsValueType.Uint8Array && bytes.Value.Length == bytes.Length =>
            $"U({bytes.Length}:{string.Join(",", bytes.Value)})",
        TsArrayValue a => "[" + string.Join(",", Enumerable.Range(0, a.Value.Count).Select(i => Read(a.Value.Get(i)))) + "]",
        TsVoid when ReferenceEquals(value, TsValue.Void) => "undefined",
        TsNull => "null",
        TsStringValue text => JsonSerializer.Serialize(text.Value),
        TsBoolValue b => b.Value ? "true" : "false",
        TsInt32Value or TsInt64Value or TsUInt64Value or TsFloat32Value or TsFloat64Value =>
            Convert.ToString(value.RawValue, System.Globalization.CultureInfo.InvariantCulture)!,
        _ => throw new InvalidOperationException($"Unexpected value carrier {value?.GetType().Name}")
    };

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("typesharp-byte-ingestion-");

        internal async Task<string> Write(string name, string source)
        {
            string path = Path.Combine(_directory.FullName, name);
            await File.WriteAllTextAsync(path, source);
            return path;
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
