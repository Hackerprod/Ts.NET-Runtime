const rejected={};
function good():string { return this[0]+"managed"; }
function replaceNative():any { this.valueOf=this.saved; return rejected; }
function replaceManaged():any { this.valueOf=good; return rejected; }
function remove():any { delete this.valueOf; return rejected; }
function short():any { return "short"; }
function fail():any { throw "original"; }
function bad():any { return rejected; }
export function main():any {
 const b:any=new String("Q"); const other:any=new String("other"); b.saved=other.toString;
 b.toString=replaceNative; b.valueOf=0; const n=String(b);
 b.toString=replaceManaged; b.valueOf=0; const m=String(b);
 b.toString=remove; const d=String(b);
 b.toString=short; b.valueOf=fail; const s=String(b);
 b.toString=fail; let f:any; try {String(b);} catch(e) { f=e; }
 b.toString=bad;b.valueOf=0; let t=false;try{String(b);}catch(e){t=true;}
 return [n,m,d,s,f,t];
}
