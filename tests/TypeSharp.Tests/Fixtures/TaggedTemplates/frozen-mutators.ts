function tag(p: any): any { return p; }
export function main(): any {
  const a = tag`x`;
  const b = tag`b${1}a${2}z`;
  let trace = "";
  const cmp = (x: string, y: string): number => { trace += "C"; return 0; };
  const keep = a.reverse() === a && a.sort(cmp) === a && a.fill("j", 1, 1) === a;
  try { a.push(); } catch(e) { trace += "p"; }
  try { a.unshift(); } catch(e) { trace += "u"; }
  try { a.splice(); } catch(e) { trace += "s"; }
  try { b.reverse(); } catch(e) { trace += "r"; }
  try { a.fill("n"); } catch(e) { trace += "f"; }
  try { b.sort(cmp); } catch(e) { trace += "t"; }
  let count = 0;
  for (const k in b) { if (k !== "raw") count++; }
  return [keep, trace[0], trace.includes("pusrf"), trace.includes("C"), trace.endsWith("t"), count, b[0], b.raw[2]];
}
