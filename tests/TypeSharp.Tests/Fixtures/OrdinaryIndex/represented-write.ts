let trace = "";
const target: any = { slot: 1 };
function receiver(): any { trace += "R"; return target; }
function key(): any { trace += "K"; return { toString: () => { trace += "C"; return "slot"; } }; }
function rhs() { trace += "V"; return 9; }
export function main() {
  trace = "";
  const result = (receiver()[key()] = rhs());
  return [result, target.slot, trace];
}
