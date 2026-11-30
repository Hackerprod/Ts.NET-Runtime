function units(s: string): any {
  let out: number[] = [];
  for (let i = 0; i < s.length; i++) out.push(s.charCodeAt(i));
  return out;
}
function tag(p: any): any { return [units(p[0]), units(p.raw[0])]; }
export function main(): any { return tag`a
bc
d e f\
g\ h\r\0`; }
