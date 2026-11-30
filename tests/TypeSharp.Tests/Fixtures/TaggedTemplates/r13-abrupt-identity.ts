let trace = "";
let a: Box;
let b: Box;
class Box {
  choice: number = 0;
  tag(x: TemplateStringsArray, r: number) { return [(this === a) as any, (this === b) as any, x[0], r]; }
  get selector() {
    trace += "G";
    if (this.choice === 2) throw "getter";
    if (this.choice === 1) return 7 as any;
    return function(s: TemplateStringsArray, n: number) { trace += "C"; return [(this === a) as any, (this === b) as any, s[0], n]; };
  }
}
function sub() { trace += "S"; return 7; }
function fail(): number { trace += "X"; throw "sub"; }
function use(m: Box) { return m.selector`x${sub()}`; }
export function main() {
  a = new Box(); b = new Box();
  const first = use(a); const second = use(b);
  b.choice = 1; let noncall = ""; let abrupt = ""; let precedence = "";
  try { use(b); } catch (e) { noncall = (e as any).name; }
  try { const m: Box = b; m.selector`x${fail()}`; } catch (e) { abrupt = e as string; }
  b.choice = 2;
  try { const m: Box = b; m.selector`x${fail()}`; } catch (e) { precedence = e as string; }
  return [first, second, noncall, abrupt, precedence, trace];
}
