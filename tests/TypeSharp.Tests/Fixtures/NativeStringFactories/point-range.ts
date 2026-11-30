function result(n:any):any {
 try { return String.fromCodePoint(n).charCodeAt(0); }
 catch (e) { const x:any=e; return x.name; }
}
export function main(): any {
 return [result(-0),result(-1),result(0x110000),result(1.2),result(NaN),result(Infinity),result(-Infinity),result(undefined),result("foo"),result("65"),result(null),result(true)];
}
