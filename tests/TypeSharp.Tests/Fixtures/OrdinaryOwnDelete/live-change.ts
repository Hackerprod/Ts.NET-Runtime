let trace = "";
const target:any = { selected: 1, other: 2, keep: 3 };
const sentinel:any = { tag: "sentinel" };
function key():any {
  const k:any = {}; k.toString = () => { trace += "C"; k.valueOf = () => { trace += "V"; return "selected"; }; return {}; }; k.valueOf = () => { trace += "X"; return "other"; };
  return k;
}
const fail:any = { toString: () => { trace += "T"; throw sentinel; }, valueOf: () => { trace += "X"; return "other"; } };
export function main() {
  const ok = delete target[key()];
  let same = false;
  try { delete target[fail]; } catch (e:any) { same = e === sentinel; }
  return [ok, same, "selected" in target, "other" in target, target.keep, trace];
}
