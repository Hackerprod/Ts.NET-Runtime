let trace = "";
let chosen: any = null;
class Fallback {
  valueOf() { trace += "v"; return {}; }
  toString() { trace += "t"; return "65"; }
}
class Reenter {
  valueOf() { trace += "r"; return String.fromCodePoint(54, 54); }
}
class Boom {
  valueOf(): number { trace += "b"; throw chosen; }
}
class Big {
  valueOf(): bigint { trace += "g"; return 1n; }
}
function evalSlot(x: any) { trace += "e"; return x; }
export function main() {
  trace = "";
  chosen = {stamp: 42};
  const a = String.fromCharCode([[[new Fallback()]]] as any, new Reenter() as any);
  const b = String.fromCodePoint(new Fallback() as any, new Reenter() as any);
  let same = false;
  try { String.fromCodePoint(evalSlot(new Fallback()), evalSlot(new Boom()), evalSlot(new Fallback())); }
  catch (e: any) { same = e === chosen; }
  let cb = "", pb = "";
  try { String.fromCharCode(new Big() as any); } catch (e: any) { cb = e.name; }
  try { String.fromCodePoint(new Big() as any); } catch (e: any) { pb = e.name; }
  return [a,b,trace,same,cb,pb,String.fromCodePoint(67)];
}
