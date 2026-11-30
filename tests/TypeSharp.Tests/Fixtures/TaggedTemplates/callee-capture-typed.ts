function alpha(p: string[], n: number): string { return "a" + p[0] + n; }
function beta(p: string[], n: number): string { return "b" + p[0] + n; }
export function main(): string {
  let f = alpha;
  const change = (): number => { f = beta; return 7; };
  const first = (f)`:${change()}`;
  return first + f`:${8}`;
}
