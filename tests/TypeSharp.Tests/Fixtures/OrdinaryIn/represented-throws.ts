let trace = "";
function value(): any { trace += "R"; return 0; }
function bad(): any {
  trace += "K";
  return { toString: () => { trace += "T"; return {}; }, valueOf: () => { trace += "V"; return {}; } };
}
function thrown(): any {
  trace += "J";
  return { toString: () => { trace += "X"; throw "sentinel"; }, valueOf: () => { trace += "Y"; return "slot"; } };
}
function failLeft(): any { trace += "L"; throw "left"; }
function failRight(): any { trace += "F"; throw "right"; }
export function main() {
  trace = "";
  let a: any, b: any, c: any, d: any;
  try { a = bad() in {slot: value()}; } catch(e: any) { a = e.name; }
  try { b = thrown() in {slot: value()}; } catch(e: any) { b = e; }
  try { c = failLeft() in {slot: value()}; } catch(e: any) { c = e; }
  try { d = thrown() in {slot: failRight()}; } catch(e: any) { d = e; }
  return [a, b, c, d, trace];
}
