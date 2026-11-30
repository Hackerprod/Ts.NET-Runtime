let trace = "";
const target: any = { slot: 1 };
function recv(): any { trace += "R"; return target; }
function bad(): any {
  trace += "K";
  return { toString: () => { trace += "T"; return {}; }, valueOf: () => { trace += "V"; return {}; } };
}
function thrown(): any {
  trace += "J";
  return { toString: () => { trace += "X"; throw "sentinel"; }, valueOf: () => { trace += "Y"; return "slot"; } };
}
function keyThrow(): any { trace += "Z"; throw "key"; }
function recvThrow(): any { trace += "Q"; throw "receiver"; }
export function main() {
  trace = "";
  let a: any = false;
  let b: any = false;
  let c: any = false;
  let d: any = false;
  try { a = delete recv()[bad()]; } catch(e: any) { a = e.name; }
  try { b = delete recv()[thrown()]; } catch(e: any) { b = e; }
  try { c = delete recv()[keyThrow()]; } catch(e: any) { c = e; }
  try { d = delete recvThrow()[thrown()]; } catch(e: any) { d = e; }
  return [a, b, c, d, "slot" in target, trace];
}
