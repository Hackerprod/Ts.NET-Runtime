let trace = "";
const marker: any = {};
function tag(p: any, n: number, m: number): number { trace += "T"; return n+m; }
function load(): any { trace += "R"; return tag; }
function fail(): number { trace += "A"; throw marker; }
function next(): number { trace += "B"; return 1; }
export function main(): any {
  try { load()`x${fail()}${next()}`; } catch(e: any) { return [trace, marker === e]; }
  return null;
}
