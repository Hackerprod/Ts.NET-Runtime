let trace = "";
let pickMethod = true;
let active: any = ordinary;
class Sampling {
  id = "initial";
  impl(p: any, n: any) { trace += "M"; return [this.id, p[0], n, trace]; }
  get tag(): any { trace += "G"; return pickMethod ? this.impl : active; }
}
function ordinary(p: any, n: any) { trace += "O"; return [this.id, p[0], n, trace]; }
let box = new Sampling();
let original = box;
function boxFromModule() { trace += "R"; return box; }
function k() { trace += "K"; return "tag"; }
function swap() {
  trace += "S";
  const other = new Sampling();
  other.id = "other";
  box = other;
  original.id = "mutated";
  active = ordinary;
  return 7;
}
function simple() { trace += "A"; return 2; }
export function main() {
  trace = "";
  box = original;
  original.id = "initial";
  pickMethod = true;
  const a = boxFromModule().tag`first${swap()}`;
  let b = "";
  try { boxFromModule()[k()]`second${simple()}`; } catch(e: any) { b = e.name; }
  const shadow: any = { id: "own", tag: ordinary };
  box = shadow;
  const c = boxFromModule().tag`third${simple()}`;
  box = { id: "unbranded" } as any;
  let d = "";
  try { boxFromModule()[k()]`fourth${simple()}`; } catch(e: any) { d = e.name; }
  box = original;
  pickMethod = false;
  const e = boxFromModule()[k()]`fifth${simple()}`;
  return [a, b, c, d, e, trace];
}
