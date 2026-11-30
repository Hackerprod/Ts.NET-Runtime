function tag(p: any, n: number): any { return p; }
function maybe(fail: boolean): number { if (fail) throw "stop"; return 1; }
export function main(fail: boolean): any {
  try { return tag`x${maybe(fail)}y`; } catch (e: any) { return e; }
}
