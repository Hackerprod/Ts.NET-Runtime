function tag(p: any, n: number): any { return p; }
export function main(): any {
  const p = tag`a\n${1}b`;
  const native: any = String.raw;
  let rejected = false;
  try { native(p.raw); } catch (e) { rejected = true; }
  return [native(p, 9), native({raw: ["c", "d"]}, 8), rejected];
}
