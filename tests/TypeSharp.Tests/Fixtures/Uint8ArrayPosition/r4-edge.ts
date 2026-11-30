let trace="";
function mark(tag:string,x:any):any {return {valueOf:()=>{trace+=tag;return x;}};}
export function main():any {
 const a = new Uint8Array([10,20,30]);
 const view = a.subarray(1);
 let b:any="", p:any="", q:any="";
 try{view.fill(mark("F",1n),mark("S",0),mark("E",1));}catch(e){b=(e as any).name;}
 try{view.with(mark("I",99),mark("R",5));}catch(e){p=(e as any).name;}
 try{view.with(mark("J",1n),mark("U",5));}catch(e){q=(e as any).name;}
 const never=mark("N",99);
 view.fill(mark("V",256+6),undefined,undefined);
 const w = view.with(mark("W",0),undefined as any);
 const no = view.includes(never,mark("X",100));
 const out=view.at(mark("A",Infinity));
 return [a,view,w,b,p,q,no,out,trace];
}
