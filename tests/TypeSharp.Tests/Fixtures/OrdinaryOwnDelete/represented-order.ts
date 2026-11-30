let trace = "";
const target: any = { slot: 1, fallback: 2, keep: 3 };
function recv(): any { trace += "R"; return target; }
function key(prefer: boolean): any {
  trace += "K";
  return {
    plain: "slot",
    toString: function() { trace += "C"; return prefer ? this.plain : {}; },
    valueOf: () => { trace += "V"; return "fallback"; }
  };
}
export function main() {
  trace = "";
  const first = delete recv()[key(true)];
  const second = delete recv()[key(false)];
  const repeat = delete recv()[key(true)];
  return [[first, second, repeat], ["slot" in target, "fallback" in target, "keep" in target], trace];
}
