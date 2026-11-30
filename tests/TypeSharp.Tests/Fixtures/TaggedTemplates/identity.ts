let cooked: any;
let raw: any;
function tag(p: any) {
  const result = [p === cooked, p.raw === raw];
  cooked = p; raw = p.raw;
  return result;
}
function first() { return tag`same`; }
function second() { return tag`same`; }
export function main() { cooked = undefined; raw = undefined; return [first(), first(), second(), second()]; }
