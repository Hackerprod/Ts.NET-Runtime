let log="";
function property(a:any) { log+="P"; return a[0]; }
function entry(a:any) { log+="E"; return a[0]; }
function key() { log+="K"; return "get"; }
export function main() {
  log="";
  const m=new Map<any,any>();
  m.set("get",entry);
  const x:any=m;
  x.get=property;
  const fromRead=x[key()];
  const a=fromRead(["read"]);
  const b=x[key()](["call"]);
  return [a,b,log];
}
