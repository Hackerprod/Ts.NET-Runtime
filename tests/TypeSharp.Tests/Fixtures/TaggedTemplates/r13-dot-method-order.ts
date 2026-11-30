let trace = "";
class Box { label = "box"; tag(p: any, n: number) { trace += "M"; return [this.label, p[0], n, trace]; } }
function own(p: any, n: number) { trace += "T"; return [this.label, p[0], n, trace]; }
function replacement(p: any, n: number) { trace += "X"; return []; }
function src(): Box { trace += "R"; return new Box(); }
export function main() {
  trace = "";
  const box = src();
  (box as any)["tag"] = own;
  function sub() { trace += "S"; (box as any)["tag"] = replacement; return 3; }
  return [box.tag`x${sub()}`, box.tag`z${4}`, trace];
}
