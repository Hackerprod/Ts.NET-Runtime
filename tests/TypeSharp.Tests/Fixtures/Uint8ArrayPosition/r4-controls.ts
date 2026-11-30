let trace="";
function mark(tag:string, x:any):any {return {valueOf:()=>{trace+=tag;return x;}};}
export function main():any {
 const a = new Uint8Array([10,20,30,40]);
 const s = a.slice(mark("A",1),undefined);
 const v = a.subarray(mark("B",1),undefined);
 const r = v.set([99],mark("C",1));
 const before = a.toReversed();
 const reverse = v.reverse();
 const n = new Uint8Array([10,20,30,40]);
 const d = n.copyWithin(1,2,undefined);
 const f = new Uint8Array([1,2,3]);
 f.fill(256+5,1,undefined);
 return [a,s,v,r,before,reverse===v,n,d===n,f,trace];
}
