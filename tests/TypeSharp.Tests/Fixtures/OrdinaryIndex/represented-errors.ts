let trace = "";
const target: any = { slot: 1 };
function bad(): any { return { toString: () => { trace += "T"; return {}; }, valueOf: () => { trace += "V"; return {}; } }; }
function thrown(): any { return { toString: () => { trace += "X"; throw "sentinel"; }, valueOf: () => { trace += "Y"; return "slot"; } }; }
export function main() {
  trace = "";
  const result: any[] = [];
  try { result.push(target[bad()]); } catch(e: any) { result.push(e.name); }
  try { target[thrown()] = (trace += "R"); } catch(e: any) { result.push(e); }
  return [result, target.slot, trace];
}
