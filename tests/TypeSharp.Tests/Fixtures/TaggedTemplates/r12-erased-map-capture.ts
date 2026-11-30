let events="";
function own(p:any,n:any) { events+="P"; return [p[0],n,events]; }
function entry(p:any,n:any) { events+="E"; return [p[0],n,events]; }
function changed(p:any,n:any) { events+="X"; return [p[0],n,events]; }
export function main() {
  events="";
  const actual = new Map<any,any>();
  const second = new Map<any,any>();
  actual.set("get", entry);
  second.set("get", changed);
  const original:any = actual;
  original.get=own;
  let current:any = actual;
  let selector="get";
  function receiver():any { events+="R"; return current; }
  function key():any { events+="K"; return selector; }
  function sub() {
    events+="S";
    current=second;
    selector="other";
    original.get=changed;
    actual.set("get", changed);
    return 8;
  }
  function typed() { events+="T"; actual.set("get",entry); return "get"; }
  function later() { events+="A"; actual.set("get",changed); return 9; }
  const a=receiver()[key()]`property${sub()}`;
  const b=actual[typed()]`storage${later()}`;
  return [a,b,events];
}
