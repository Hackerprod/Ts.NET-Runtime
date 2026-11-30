function tag(p: any): any { return p; }
export function main(): any {
  const p = tag`a`; const r = p.raw;
  let log = "";
  try { p[0] += "b"; } catch (e) { log += "A"; }
  try { p.raw = []; } catch (e) { log += "B"; }
  try { r.length = 0; } catch (e) { log += "C"; }
  try { p.arbitrary = 1; } catch (e) { log += "D"; }
  try { delete p.raw; } catch (e) { log += "E"; }
  try { r.push("b"); } catch (e) { log += "F"; }
  try { p.pop(); } catch (e) { log += "G"; }
  try { p.shift(); } catch (e) { log += "H"; }
  try { p.unshift("b"); } catch (e) { log += "I"; }
  const normal = ["a"]; normal.push("b");
  return [log, delete p.arbitrary, p["length"], p["raw"] === r, r[0], p[0], p["00"], p[0.5], p[-1], normal.length];
}
