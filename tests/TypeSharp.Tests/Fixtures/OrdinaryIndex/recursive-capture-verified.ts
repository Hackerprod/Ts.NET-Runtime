export function main(): any {
  let trace = "";
  let old: any = {a: 1, b: 2, "TypeSharp.VM.Memory.TsObject": 9};
  let slot: any = old;
  let inner: any = {x: "a", toString: () => { trace += "I"; return "x"; }};
  let key: any = {toString: () => { trace += "K"; return ({x: "a"} as any)[inner]; }};
  let alias: any = key;
  function receiver(): any { trace += "R"; return slot; }
  function selector(): any { trace += "S"; return alias; }
  function value(): any {
    trace += "V";
    slot = {a: 30, b: 40, "[object Object]": 90};
    alias = {};
    return 7;
  }
  let initial = receiver()[selector()];
  let assigned = (receiver()[selector()] = value());
  key.toString = () => { trace += "B"; return "b"; };
  return [initial, assigned, old.a, old.b, old["TypeSharp.VM.Memory.TsObject"], slot.a, old[key], trace];
}
