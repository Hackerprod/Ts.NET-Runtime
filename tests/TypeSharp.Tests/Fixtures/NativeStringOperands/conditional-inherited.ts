
let trace:string="";
class Parent {
 valueOf():number { trace=trace+"N"; return 1; }
 toString():string { trace=trace+"S"; return "A"; }
}
class Child extends Parent {}
class Over extends Parent { valueOf():number {trace=trace+"V"; return 2;} }
export function main():any {
 const s="ZA";
 const exact:any=new Parent();
 const inherited:any=new Child();
 const override:any=new Over();
 const own:any={ valueOf:()=>{trace=trace+"n";return 1;}, toString:()=>{trace=trace+"t";return "A";} };
 const F=String.fromCharCode;
 const P=String.fromCodePoint;
 const op:any=inherited;
 const results:any[]=[];
 trace=""; try { const result0:any=s.padStart(op,op); results.push([result0,trace]); } catch(e:any) {results.push([e.name,trace]);}
 trace=""; try { const result1:any=s.padEnd(op,op); results.push([result1,trace]); } catch(e:any) {results.push([e.name,trace]);}
 trace=""; try { const result2:any="".padStart(op,op); results.push([result2,trace]); } catch(e:any) {results.push([e.name,trace]);}
 trace=""; try { const result3:any="".padEnd(op,op); results.push([result3,trace]); } catch(e:any) {results.push([e.name,trace]);}
 trace=""; try { const result4:any=s.replace(op,op); results.push([result4,trace]); } catch(e:any) {results.push([e.name,trace]);}
 trace=""; try { const result5:any=s.replaceAll(op,op); results.push([result5,trace]); } catch(e:any) {results.push([e.name,trace]);}
 trace=""; try { const result6:any=s.split(op,op); results.push([result6,trace]); } catch(e:any) {results.push([e.name,trace]);}
 return results;
}
