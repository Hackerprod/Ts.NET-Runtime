function own(p: string[], n: number): string { return "own:" + p[0] + n; }
const native: any = String.raw;
export function main(): any {
  const String = { raw: own };
  const f: any = native;
  return [(String.raw)`x\n${3}`, f`x\n${4}`];
}
