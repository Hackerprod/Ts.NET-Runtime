let trace = "";
const marker: any = {};
class Owner { tag(p: any, n: number): number { trace += "T"; return n; } }
function fail(): Owner { trace += "R"; throw marker; }
function sub(): number { trace += "S"; return 1; }
export function main(): any {
  try { (fail().tag)`x${sub()}`; } catch (e: any) { return [trace, e === marker]; }
  return null;
}
