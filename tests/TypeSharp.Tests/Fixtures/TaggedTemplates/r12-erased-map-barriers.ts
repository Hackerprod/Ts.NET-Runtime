let events="";
function entry(p:any,n:any) { events+="E"; return [p[0],n,events]; }
function property(p:any,n:any) { events+="P"; return [p[0],n,events]; }
function key():any { events+="K"; return "get"; }
function arg() { events+="S"; return 5; }
function abrupt():any { events+="A"; throw "stop"; }
function missing():any { events+="N"; return null; }
function objkey():any { events+="O"; return { toString: () => { events+="C"; return "get"; } }; }
export function main() {
  events="";
  const typed=new Map<any,any>();
  typed.set("get",entry);
  typed.set("custom",entry);
  typed.set(7,entry);
  const erased:any=typed;
  erased.get=undefined;
  let a:any="";
  try { erased[key()]`a${arg()}`; } catch(e:any) { a=e.name; }
  erased.get=11;
  let b:any="";
  try { erased[key()]`b${abrupt()}`; } catch(e:any) { b=e; }
  let c:any="";
  try { missing()[objkey()]`c${arg()}`; } catch(e:any) { c=e.name; }
  const plain:any={get:property};
  const d=plain[key()]`plain${arg()}`;
  let e:any=null;
  let f:any=null;
  try { e=erased["custom"]`string${arg()}`; } catch(err:any) { e=err.name; }
  try { f=erased[7]`number${arg()}`; } catch(err:any) { f=err.name; }
  return [a,b,c,d,e,f,events];
}
