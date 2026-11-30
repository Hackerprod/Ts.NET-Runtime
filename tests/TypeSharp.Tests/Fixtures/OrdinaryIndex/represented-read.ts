let trace = "";
const target: any = { slot: 11, fallback: 12, "0": 13, "true": 14, "null": 15, "undefined": 16, "[object Object]": 17 };
function receiver(): any { trace += "R"; return target; }
function key(): any { trace += "K"; return { label: "slot", toString: function() { trace += "T"; return this.label; }, valueOf: () => { trace += "V"; return "fallback"; } }; }
export function main() {
  trace = "";
  const first = receiver()[key()];
  const second = target[{ toString: () => { trace += "O"; return {}; }, valueOf: () => { trace += "F"; return "fallback"; } }];
  const third = target[{ toString: 7, valueOf: () => { trace += "N"; return -0; } }];
  return [first, second, third, target[{ toString: () => true }], target[{ toString: () => null }], target[{ toString: () => undefined }], target[{}], trace];
}
