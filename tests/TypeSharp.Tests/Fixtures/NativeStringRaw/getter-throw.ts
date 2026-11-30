let trace="";
class Source { get length():number {trace+="T";throw "stop";} }
export function main():any {
 const s:any=new Source();
 let ingest:any; try { new Uint8Array(s); } catch(e:any) {ingest=e;}
 const before=trace; trace="";
 let raw:any; try {const root:any=String; root.raw({raw:s});} catch(e:any) {raw=e;}
 return [ingest,before,raw,trace];
}
