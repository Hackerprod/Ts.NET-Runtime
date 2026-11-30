using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TypeSharp.Hosting;
using TypeSharp.Runtime.Generations;
using TypeSharp.VM.Memory;
using TypeSharp.VM.Bytecode;
using Vm = TypeSharp.VM.Interpreter.Interpreter;
using Xunit;

namespace TypeSharp.Tests;

public sealed class Uint8ArrayNominalConversionTests
{
    // Frozen exact same-source Hosting and Node expectations. The global case
    // intentionally preserves this VM's out-of-scope unary-plus behavior.
    [Theory]
    [InlineData("abrupt.ts", "112ee9395f5e4446ee145031af6389f42918bc7275ee27a00427b1afbc91f4a4", "let t=\"\";\nclass Mark { tag:string; ret:number; valueOf():number{t+=this.tag; if(this.tag===\"X\")throw \"X\";return this.ret;} }\nfunction mark(tag:string,ret:number):any{const x=new Mark(); x.tag=tag; x.ret=ret;return x;}\nfunction main():any{\n const a=new Uint8Array([7,9,12]); let f:any=\"\";let c:any=\"\";let w:any=\"\";let s:any=\"\";let r:any=\"\";\n try{a.fill(mark(\"V\",3),mark(\"X\",1),mark(\"N\",2));}catch(e){f=e;}\n try{a.copyWithin(mark(\"T\",0),mark(\"X\",1),mark(\"N\",2));}catch(e){c=e;}\n try{a.with(mark(\"I\",99),mark(\"X\",1));}catch(e){w=e;}\n try{a.set({length:mark(\"N\",1),0:mark(\"N\",3)},mark(\"X\",1));}catch(e){s=e;}\n try{new Uint8Array([mark(\"F\",8),mark(\"X\",0),mark(\"N\",2)]);}catch(e){r=e;}\n return [f,c,w,s,r,a,t];\n}\n", "[\"X\",\"X\",\"X\",\"X\",\"X\",Uint8Array(3)[7,9,12],\"VXTXIXXFX\"]")]
    [InlineData("controls.ts", "f89b26041c10f2824602b13800edf4c34777790449f7959d2a540b5073e7dc48", "let t=\"\";\nclass Base { valueOf():number {t+=\"P\";return 1;} toString():string{t+=\"Q\";return \"2\";} }\nclass Child extends Base {}\nclass StaticOnly { static valueOf():number{t+=\"S\";return 1;} static toString():string{t+=\"T\";return \"2\";} }\nclass Throws { valueOf():number {t+=\"X\";throw \"boom\";} toString():string{t+=\"N\";return \"1\";} }\nfunction main():any {\n const a=new Uint8Array([7,9,12]); const hook:any=new Child(); hook.valueOf=()=>{t+=\"O\";return {};};\n const stat:any=new StaticOnly(); const throws:any=new Throws(); const empty=new Uint8Array([]); let fail:any=\"\";\n const items:any[]=[a.at(hook),a.at(stat),a.includes(throws,undefined),a.lastIndexOf(9),a.lastIndexOf(9,undefined),empty.indexOf(7,throws)];\n hook.valueOf=undefined;\n const shadow=a.at(hook); hook.toString=undefined;\n let err:any=\"\";try{a.at(hook);}catch(e){const error:any=e;err=error.name;}\n try{a.with(99,throws);}catch(e){fail=e;}\n return [items,shadow,err,fail,a,t];\n}\n", "[[12,7,false,1,-1,-1],12,\"TypeError\",\"boom\",Uint8Array(3)[7,9,12],\"OQQX\"]")]
    [InlineData("defaults.ts", "89deb094d82713246e25978a3e2bd1f6de4dee1f381f33500445f8dddf6874d8", "let trace=\"\";\nclass X { valueOf():number {trace+=\"X\";throw \"x\";} }\nclass Y { toString():any {trace+=\"Y\";return {}; } }\nfunction main():any{\n const a=new Uint8Array([1,2,1]); const e=new Uint8Array([]); const x:any=new X(); const y:any=new Y();\n const omitted=a.lastIndexOf(1); const explicit=a.lastIndexOf(1,undefined); const noArg=a.indexOf(x);\n const empty=e.indexOf(1,x); let first:any=\"\"; let second:any=\"\";\n try{e.at(x)}catch(e){first=e;}\n try{a.at(y)}catch(e){const error:any=e;second=error.name;}\n return [omitted,explicit,noArg,empty,first,second,trace];\n}\n", "[2,0,-1,-1,\"x\",\"TypeError\",\"XY\"]")]
    [InlineData("global-boundary.ts", "c5f006d14bf55b9643a2807b62f060961734f29a1e625cf6ff9cedd7cc0a153e", "let t=\"\";\nclass Base { valueOf():number {t+=\"P\";return 1;} }\nclass Child extends Base {}\nfunction main():any {\n const x:any=new Child(); const a=new Uint8Array([7,9]);\n return [+x,t,a.at(x),t];\n}\n", "[Object<Child>,\"\",9,\"P\"]")]
    [InlineData("keys.ts", "5c6b8a8b7dc42ee6aeb81c5c315d89b5f28ec75e86c4a9be7bcab87ffb7006d6", "let t=\"\";\nclass Key { valueOf():number{t+=\"V\";return 0;} toString():string{t+=\"K\";return \"1\";} }\nclass Byte { valueOf():number{t+=\"B\";return 260;} }\nfunction main():any {\n const a=new Uint8Array([7,9]); const key:any=new Key(); const byte:any=new Byte();\n const x=a[key]; a[key]=byte; const bad:any={toString:()=>{t+=\"T\";return \"10\";}}; a[bad]=byte;\n return [x,a,t];\n}\n", "[9,Uint8Array(2)[7,4],\"KKBTB\"]")]
    [InlineData("leaf-abrupt.ts", "252ee0133b3da20d4ed30e92e909ae51a08f61c9c0ff36c5756a3b1fe348cc18", "let t=\"\";\nclass End {toString():string {t+=\"E\";throw \"end\";}}\nfunction main():any {\n const b=new Uint8Array([7,9]);\n let thrown=\"\";\n try {b.at([0 as any,[new End()]] as any);}catch(e){thrown=e as any;}\n return [thrown,b,t];\n}\n", "[\"end\",Uint8Array(2)[7,9],\"E\"]")]
    [InlineData("leaf-liveness.ts", "ec7a5cf9d783e3a2ea1030116fa4413417af797caca63c73ddfbc3183045f8cd", "let t=\"\";\nlet a:any[];\nclass Leaf {\n valueOf():number {t+=\"N\";return 0;}\n toString():string {t+=\"L\";a[1]=new End();a.push(new Leaf());return \"1\";}\n}\nclass End {toString():string {t+=\"E\";return \"2\";}}\nfunction main():any {\n a=[new Leaf() as any,0];\n const b=new Uint8Array([7,9]);\n const n=b.at(a as any);\n const c:any[]=[new End()];\n const d:any[]=[c,c];\n return [n,b.at(d as any),t];\n}\n", "[7,7,\"LEEE\"]")]
    [InlineData("numeric-join.ts", "5e7dd6a12afbf85dee82f9059ca3c4401aa62c9318e050d4658c74af4183a6f0", "let t=\"\";\nclass P { toString():string{t+=\"P\";return \"1\";} valueOf():number{t+=\"V\";return 258;} }\nfunction main():any {\n const x:any=new P(); const a=new Uint8Array([7,9]); const group:any=[x];\n return [new Uint8Array([group]),a.at(group),t];\n}\n", "[Uint8Array(1)[1],9,\"PP\"]")]
    [InlineData("positions.ts", "6751e74b21d88a0d3d072f38430ced9474d6e3114d1b90399646a8223d176989", "let t=\"\";\nclass Base { n:number; label:string; valueOf():number{t+=this.label;return this.n;} }\nclass Child extends Base {}\nclass BaseForReverse { valueOf():number{t+=\"R\";return 2;} }\nfunction main():any {\n const a=new Uint8Array([7,9,7,12]);\n const p:any=new Base(); p.n=-1; p.label=\"A\"; const q:any=new Child(); q.n=2; q.label=\"B\"; const end:any=new Child(); end.n=4; end.label=\"C\";\n const needle:any=new Child(); needle.n=7; needle.label=\"N\";\n const raw:any=a; const reverse:any=new BaseForReverse();\n return [a.at(p),a.includes(9,q),a.indexOf(7,q),a.lastIndexOf(7,reverse),a.indexOf(needle,q),raw.at(p),a.slice(q,end),a.subarray(q,end),t];\n}\n", "[12,false,2,2,-1,12,Uint8Array(2)[7,12],Uint8Array(2)[7,12],\"ABBRBABCBC\"]")]
    [InlineData("primitive-tags.ts", "070b7140fd80161c17eb225ea003e1fec16d2948ef53aa4c4cb59a99bd5c9b50", "let t=\"\";\nclass P { p:any; valueOf():any {t+=\"V\";return this.p;} toString():string{t+=\"T\";return \"1\";} }\nfunction main():any {\n const a=new Uint8Array([7,9,12]);\n const p:any=new P();\n p.p=undefined;const u=a.at(p);\n p.p=null;const n=a.at(p);\n p.p=true;const b=a.at(p);\n p.p=\"2\";const s=a.at(p);\n p.p=2;const d=a.at(p);\n p.p={};const f=a.at(p);\n return [u,n,b,s,d,f,t];\n}\n", "[7,7,9,12,12,9,\"VVVVVVT\"]")]
    [InlineData("retained.ts", "3b3dc935ce0aee708b21cc303c30935deaaf9a9cac04703a5cb09f4a7aa1b95b", "let count=0;\nclass B { valueOf():number{count+=1;return 1;} }\nclass C extends B {}\nlet retained:any;\nfunction seed():any {retained=new C();return retained;}\nfunction again():any {let a=new Uint8Array([7,9]);return [a.at(retained),count,retained];}\nfunction main():any {let saved=seed();let got=again();return [got[0],got[1],saved===got[2]];}\n", "[9,1,true]")]
    [InlineData("shape-boundaries.ts", "0a19935f30bdfd016f54065ce1b5465b574a92bf5e3ad5a8e044063c9ce90f1b", "let t=\"\";\nclass Base { toString():string{t+=\"B\";return \"1\";} valueOf():number {t+=\"P\";return 1;} }\nclass Child extends Base { valueOf=undefined; }\nclass Grand extends Base { static valueOf():number{t+=\"S\";return 2;} }\nclass Own { valueOf=()=>{t+=\"O\";return 2;}; }\nfunction main():any {\n const a=new Uint8Array([7,9,12]);const x:any=new Child();const y:any=new Grand();const z:any=new Own();\n return [a.at(x),a.at(y),a.at(z),t];\n}\n", "[9,9,12,\"BPO\"]")]
    [InlineData("slot-replacement.ts", "5e5ebdb8648668ee4fb251e822932fc79033cbe7b94d338b4151572e561594b2", "let t=\"\";\nclass Base {\n toString():string{t+=\"P\";return \"0\";}\n valueOf():any {t+=\"B\";const self:any=this;self.toString=()=>{t+=\"R\";return \"1\";};return {};}\n}\nclass Child extends Base { }\nfunction main():any {\n const a=new Uint8Array([7,9]);\n const p:any=new Child();\n return [a.at(p),t];\n}\n", "[9,\"BR\"]")]
    [InlineData("source-generator.ts", "69a25c060a21e66dd87b10ef458fcecb9e667cbcf2521614648280b540698360", "let t=\"\";\nclass B { valueOf():number{t+=\"B\";return 264;} }\nclass C extends B {}\nfunction* generate():any {t+=\"A\";yield new C();t+=\"Z\";}\nfunction main():any {\n const g:any=generate();\n return [new Uint8Array(g),t];\n}\n", "[Uint8Array(1)[8],\"AZB\"]")]
    [InlineData("source-set.ts", "11979c780cf3b4afc1a35a056fa45db2cda585c63d4e16a094627fe7d95786c9", "let t=\"\";\nclass B { valueOf():number{t+=\"B\";return 264;} }\nclass C extends B {}\nfunction main():any {\n const a:any=new C();const b:any=new C();\n return [new Uint8Array(new Set([a,b])),t];\n}\n", "[Uint8Array(2)[8,8],\"BB\"]")]
    [InlineData("sources.ts", "0d2843dc81d265a979d6ad639ce478acfddff209c505b15bcd36ec5231660c66", "let t=\"\";\nclass Len { valueOf():number {t+=\"L\";return 2;} }\nclass Byte { valueOf():number {t+=\"B\";return 264;} toString():string {t+=\"T\";return \"9\";} }\nclass Source { get length():any {t+=\"G\";return new Len();} valueOf():number{t+=\"X\";return 4;} toString():string{t+=\"Y\";return \"4\";} }\nclass Bare { valueOf():number{t+=\"U\";return 3;} }\nfunction* byGen():any {yield new Byte();}\nfunction main():any {\n const byte:any=new Byte(); const source:any=new Source(); source[0]=byte; source[1]=byte;\n const set=new Set<any>(); set.add(byte);\n const map=new Map<any,any>();map.set(byte,byte);\n const bare:any=new Bare();\n return [new Uint8Array([byte]),new Uint8Array({length:new Len(),0:byte,1:byte}),new Uint8Array(source),new Uint8Array(set),new Uint8Array(byGen()),new Uint8Array(map),new Uint8Array(bare),t];\n}\n", "[Uint8Array(1)[8],Uint8Array(2)[8,8],Uint8Array(2)[8,8],Uint8Array(1)[8],Uint8Array(1)[8],Uint8Array(1)[0],Uint8Array(0)[],\"BLBBGLBBBBTT\"]")]
    [InlineData("text-boundaries.ts", "73c7fed6a7c810ca8413659aed0a89422575cc4886454be62808f24dc6116bed", "let t=\"\";\nclass Parent { toString():string{t+=\"P\";return \"12\";} valueOf():number{t+=\"V\";return 258;} }\nclass Child extends Parent {}\nclass TextFallback { toString():any{t+=\"O\";return {};} valueOf():number{t+=\"F\";return 5;} }\nfunction main():any{\n const p:any=new Parent(), c:any=new Child(), f:any=new TextFallback();\n const map=new Map<any,any>();\n map.set(c,p); map.set(f,[c]);\n const a=new Uint8Array(map);\n return [a,t];\n}\n", "[Uint8Array(2)[0,0],\"PPOFP\"]")]
    [InlineData("writes.ts", "2dc33aab0eb5977f48e78686d5209c7b1a33bfbc1ddd025b29fb52a42b708762", "let t=\"\";\nclass NumberHook { n:number; label:string; valueOf():any{t+=this.label;return this.n;} }\nclass TextHook extends NumberHook { valueOf():any{t+=\"O\";return {};} toString():string {t+=this.label;return \"\"+this.n;} }\nfunction main():any{\n const value:any=new TextHook(); value.n=258; value.label=\"V\"; const start:any=new NumberHook(); start.n=1;start.label=\"S\"; const end:any=new NumberHook(); end.n=3;end.label=\"E\"; const zero:any=new NumberHook();zero.n=0;zero.label=\"Z\";\n const a=new Uint8Array([7,9,12,14]); const b=new Uint8Array([7,9,12,14]); const c=new Uint8Array([7,9,12,14]);\n const f=a.fill(value,start,end); const w=b.copyWithin(zero,start,end); const r=c.with(start,value);\n const s=c.set({length:start,0:value},start);\n return [a,b,c,r,f===a,w===b,r===c,s,t];\n}\n", "[Uint8Array(4)[7,2,2,14],Uint8Array(4)[9,12,12,14],Uint8Array(4)[7,2,12,14],Uint8Array(4)[7,2,12,14],true,true,false,undefined,\"OVSEZSESOVSSOV\"]")]

    [InlineData("array-path.ts", "48654c73b70d729c6af4538352141496252b2d5c6e8322cdf2882e7389157280", "let t=\"\";\nlet path:any[];\nclass Shrink {\n toString():string {t+=\"S\";path.pop();return \"1\";}\n}\nclass Text {\n toString():string {t+=\"T\";return \"1\";}\n}\nfunction main():any {\n const bytes=new Uint8Array([7,9]);\n path=[new Shrink() as any,new Text()];\n const shrunk=bytes.at(path as any);\n const cyclic:any[]=[0];\n cyclic[0]=cyclic;\n const shared:any[]=[[new Text()]];\n return [shrunk,bytes.at(cyclic as any),bytes.at(shared as any),t];\n}\n", "[7,7,9,\"ST\"]")]
    [InlineData("keys-join.ts", "34989dec1212d5cfd6d247b887769bda1a6b29d74fed5b9c73ab2388196db9f2", "let t=\"\";\nclass Key {\n valueOf():number {t+=\"N\";return 0;}\n toString():string {t+=\"K\";return \"1\";}\n}\nclass End {\n toString():string {t+=\"E\";throw \"stop\";}\n}\nclass Payload { valueOf():number {t+=\"P\";return 260;} }\nfunction main():any {\n const bytes=new Uint8Array([7,9]);\n const key:any=[[new Key()]];\n const path:any=[0 as any,[new End()]];\n const payload:any=new Payload();\n const before=bytes[key];\n bytes[key]=payload;\n let caught=\"\";\n try{bytes[path]=payload;}catch(e){caught=e as any;}\n return [before,bytes,caught,t];\n}\n", "[9,Uint8Array(2)[7,4],\"stop\",\"KKPE\"]")]
    [InlineData("live-writes.ts", "866a92546854629aa0e9711337e6f9754fa30355d55c3c4c37db059eae2fa376", "let t=\"\";\nlet src:any;\nlet view:Uint8Array;\nclass Off { valueOf():number {t+=\"O\";return 1;} }\nclass Len { valueOf():number {t+=\"L\";return 3;} }\nclass First {valueOf():number {t+=\"F\";src.length=0;src[1]=new Second();return 21;} }\nclass Second {valueOf():number {t+=\"S\";src[2]=new End();return 22;} }\nclass End {valueOf():number {t+=\"E\";throw \"stop\";} }\nclass Start {valueOf():number {t+=\"C\";view[0]=41;return 0;} }\nfunction main():any {\n const bytes=new Uint8Array([10,11,12,13,14]);\n view=bytes.subarray(1);\n const offset:any=new Off();const start:any=new Start();\n const identity=view.copyWithin(1,start,3)===view;\n const copied=bytes.slice();\n src={length:new Len(),0:new First(),1:new End(),2:0};\n let caught=\"\";\n try {view.set(src,offset);}catch(e){caught=e as any;}\n return [copied,bytes,view,identity,caught,t];\n}\n", "[Uint8Array(5)[10,41,41,12,13],Uint8Array(5)[10,41,21,22,13],Uint8Array(4)[41,21,22,13],true,\"stop\",\"COLFSE\"]")]
    [InlineData("map-live.ts", "782bee1b208058ed29c9e033ed8751023b27477baebdcad4dd47d3dead5e1f42", "let t=\"\";\nlet m:Map<any,any>;\nclass First {\n toString():string {t+=\"F\";m.set(new Never(),new Never());return \"first\";}\n}\nclass End {\n toString():string {t+=\"E\";throw \"stop\";}\n}\nclass Never {\n toString():string {t+=\"N\";return \"never\";}\n}\nfunction main():any {\n m=new Map<any,any>();m.set(new First(),[new End()]);m.set(new Never(),new Never());\n let caught=\"\";\n try{new Uint8Array(m);}catch(e){caught=e as any;}\n return [caught,t,m.size];\n}\n", "[\"stop\",\"FE\",3]")]

    public async Task ByteConsumersResolveOnlyVerifiedNominalSlots(string name, string hash, string source, string expected)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(source);
        Assert.Equal(hash, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        var folder = Directory.CreateTempSubdirectory("typesharp-uint8-slot-");
        try
        {
            string script = Path.Combine(folder.FullName, name);
            await File.WriteAllBytesAsync(script, bytes);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(script).BuildAsync();
            Assert.Equal(expected, Show(runtime.Invoke("main")));
            if (name == "retained.ts")
            {
                var saved = Assert.IsType<TsObjectValue>(runtime.Invoke("seed"));
                var observed = Assert.IsType<TsArrayValue>(runtime.Invoke("again"));
                Assert.Equal("9", Show(observed.Value.Get(0)));
                Assert.Equal("2", Show(observed.Value.Get(1)));
                Assert.Same(saved.Value, Assert.IsType<TsObjectValue>(observed.Value.Get(2)).Value);
                Assert.NotSame(saved.Value, Assert.IsType<TsObjectValue>(runtime.Invoke("seed")).Value);
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SlotOnlyLineageRemapsDuplicatePrivateMethodsAndDoesNotCrossGenerations()
    {
        var dir = Directory.CreateTempSubdirectory("typesharp-uint8-link-");
        try
        {
            var a = Path.Combine(dir.FullName, "alpha.ts");
            var b = Path.Combine(dir.FullName, "bravo.ts");
            const string source = """
                class Parent { valueOf(): number { return INDEX; } }
                class Child extends Parent {}
                export function makeTAG(): any { return new Child(); }
                export function takeTAG(p: any): any { return new Uint8Array([7,9,12]).at(p); }
                """;
            await File.WriteAllTextAsync(a, source.Replace("INDEX", "1").Replace("TAG", "Alpha"));
            await File.WriteAllTextAsync(b, source.Replace("INDEX", "2").Replace("TAG", "Bravo"));
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(a).AddSourceFile(b).BuildAsync();
            var generation = Assert.IsType<RuntimeGeneration>(runtime.ActiveGeneration);
            var reserved = new HashSet<string>(StringComparer.Ordinal);
            var linked = TypeSharpRuntime.CreateLinkedModule(generation, reserved, reserved);
            Assert.Null(linked.Uint8LengthOrigins);
            Assert.NotNull(linked.Uint8SlotOrigins);
            var vm = new Vm();
            var alpha = Assert.IsType<TsObjectValue>(vm.Execute(linked, "makeAlpha"));
            var bravo = Assert.IsType<TsObjectValue>(vm.Execute(linked, "makeBravo"));
            var relinked = TypeSharpRuntime.CreateLinkedModule(generation, reserved, reserved);
            Assert.NotSame(linked, relinked);
            Assert.Equal("9", Show(vm.Execute(relinked, "takeBravo", [alpha])));
            Assert.Equal("12", Show(vm.Execute(relinked, "takeAlpha", [bravo])));
            var unrelated = TypeSharpRuntime.CreateLinkedModule(new RuntimeGeneration(generation.Id, generation.Modules),
                reserved, reserved);
            Assert.Equal("7", Show(vm.Execute(unrelated, "takeAlpha", [bravo])));
            using var bytes = new MemoryStream();
            BytecodeSerializer.Serialize(bytes, linked);
            bytes.Position = 0;
            var restored = BytecodeSerializer.Deserialize(bytes);
            Assert.Equal("7", Show(vm.Execute(restored, "takeAlpha", [bravo])));
            var fresh = Assert.IsType<TsObjectValue>(vm.Execute(restored, "makeBravo"));
            Assert.Equal("12", Show(vm.Execute(restored, "takeAlpha", [fresh])));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private static string Show(TsValue? v) => v switch
    {
        TsVoid => "undefined",
        TsNull => "null",
        TsBoolValue b => b.Value ? "true" : "false",
        TsStringValue s => JsonSerializer.Serialize(s.Value),
        TsArrayValue a => "[" + string.Join(",", Enumerable.Range(0, a.Value.Count).Select(i => Show(a.Value.Get(i)))) + "]",
        TsUint8ArrayValue b => "Uint8Array(" + b.Length + ")[" + string.Join(",", b.Value) + "]",
        TsObjectValue o => "Object<" + o.Value.TypeName + ">",
        TsInt32Value n => n.Value.ToString(CultureInfo.InvariantCulture),
        TsInt64Value n => n.Value.ToString(CultureInfo.InvariantCulture),
        TsFloat32Value n => n.Value.ToString("R", CultureInfo.InvariantCulture),
        TsFloat64Value n => n.Value.ToString("R", CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException("Unexpected result carrier: " + v?.GetType().Name)
    };
}
