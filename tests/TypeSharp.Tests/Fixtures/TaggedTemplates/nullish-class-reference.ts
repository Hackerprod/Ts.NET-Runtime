class C { tag(p: any, n: number): number { return n; } }
export function main(): string {
  let trace = "";
  const v = null as any;
  function resolve(): C { trace += "R"; return v as C; }
  function sub(): number { trace += "S"; return 1; }
  try { (resolve().tag)`x${sub()}`; } catch (e: any) { trace += e.name; }
  return trace;
}
