let trace = "";
const target:any = { gone: undefined, named: 2, keep: 3 };
function recv():any { trace += "R"; return target; }
function key(label:string, field:string):any {
  trace += label;
  return { toString: () => { trace += "C"; return field; } };
}
function skip(x:any):any { trace += "S"; return x; }
function clsObj():any { return new OrdinaryBoundary(); }
class OrdinaryBoundary { keep = 3; }
export function main() {
  const read = recv()[key("A","keep")];
  recv()[key("B","keep")] = 4;
  const nonref = delete (recv()[key("N","keep")] as any);
  const before = "gone" in target;
  const computed = delete recv()[key("D","gone")];
  const named = delete recv().named;
  const again = delete recv().named;
  const live = delete recv()?.[key("L","absent")];
  const deadN = delete skip(null)?.[key("X","keep")];
  const deadU = delete skip(undefined)?.[key("Y","keep")];
  const excluded = delete clsObj().absent;
  return [[read, nonref, before, computed, named, again, live, deadN, deadU, excluded], ["gone" in target, "named" in target, target.keep], trace];
}
