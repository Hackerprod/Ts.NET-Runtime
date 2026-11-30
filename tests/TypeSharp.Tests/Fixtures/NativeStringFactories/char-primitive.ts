export function main(): any {
 const a:any="66", b:any=null, c:any=true, d:any=undefined, e:any="0x43";
 const s=String.fromCharCode(a,b,c,d,e,NaN,Infinity,-Infinity);
 return [s.length,s.charCodeAt(0),s.charCodeAt(1),s.charCodeAt(2),s.charCodeAt(3),s.charCodeAt(4),s.charCodeAt(5),s.charCodeAt(6),s.charCodeAt(7)];
}
