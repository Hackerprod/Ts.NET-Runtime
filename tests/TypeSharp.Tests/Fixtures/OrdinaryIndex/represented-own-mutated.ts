let trace = "";
const target: any = { a: 1, b: 2 };
function rhs(key: any) {
  key.toString = () => { trace += "U"; return "b"; };
  return 5;
}
export function main() {
  trace = "";
  const key: any = {};
  key.toString = () => { trace += "T"; return "a"; };
  const first = target[key];
  target[key] = rhs(key);
  return [first, target.a, target.b, trace];
}
