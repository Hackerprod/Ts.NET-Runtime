export function main() {
  const d = new Date(0);
  const a: number = d.setTime(2);
  const b: number = d.setUTCFullYear(2000, 1, 29);
  const c: number = d.setUTCMonth(2);
  const e: number = d.setUTCDate(0);
  const f: number = d.setUTCHours(24, 1, 2, 3);
  const g: number = d.setUTCMinutes(-1, 4);
  const h: number = d.setUTCSeconds(61);
  const i: number = d.setUTCMilliseconds(-4);
  return [a,b,c,e,f,g,h,i,d.toISOString()];
}
