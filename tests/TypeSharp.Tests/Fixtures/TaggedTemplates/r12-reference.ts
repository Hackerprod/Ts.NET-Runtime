let trace = "";
class PairTag {
  id: string;
  constructor(id: string) { this.id = id; }
  first(p: any, a: any) { trace += "F"; return [this.id, p[0], p.raw[1], a, trace]; }
  second(p: any, a: any) { trace += "D"; return [this.id, p[0], p.raw[1], a, trace]; }
}
const saved = new PairTag("old");
function key(a: boolean) { trace += "K"; return a ? "first" : "second"; }
export function main() {
  trace = "";
  let pick = saved;
  // Pick has an alias initializer; nominate the exact direct local for the
  // method lane and use a distinct own reference to expose reassignment.
  const one = new PairTag("one");
  const two = new PairTag("two");
  const a = one[key(true)]`a${6}\n`;
  const b = two[key(false)]`b${8}\t`;
  function own(p: any, n: any) { trace += "O"; return [this === saved, this.id, p[0], n, trace]; }
  function swap() { pick = two; saved.id = "mutated"; trace += "S"; return 9; }
  (saved as any)["own"] = own;
  const c = (pick as any)["own"]`c${swap()}`;
  saved.id = "old";
  return [a, b, c];
}
