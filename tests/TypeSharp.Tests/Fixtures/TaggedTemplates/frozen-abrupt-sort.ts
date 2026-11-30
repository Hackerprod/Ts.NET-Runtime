function tag(p: any): any { return p; }
export function main(): any {
  const sent = {};
  const p = tag`b${1}a`;
  const f = (x: string, y: string): number => { throw sent; };
  try { p.sort(f); } catch (e: any) { return [e === sent, p[0], p[1], p.raw[1]]; }
  return null;
}
