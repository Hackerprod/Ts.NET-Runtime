let trace = "";
class Holder {
  name = "holder";
  get tag(): any { trace += "G"; return tag; }
}
function tag(p: any, n: any) { trace += "T"; return [this.name, p[0], n, trace]; }
let fixed = new Holder();
function getHolder() { trace += "R"; return fixed; }
function key() { trace += "K"; return "tag"; }
function sub() { trace += "S"; return 5; }
export function install(value: any) { fixed = value; }
export function exposeOwn() { return tag; }
export function expose() { return fixed; }
export function main() {
  trace = "";
  try {
    const a = getHolder()[key()]`known${sub()}`;
    return [a, trace];
  } catch (e: any) { return [e.name, trace]; }
}
