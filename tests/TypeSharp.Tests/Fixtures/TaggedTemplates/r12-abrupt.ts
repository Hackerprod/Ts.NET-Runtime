let log = "";
class Stage {
  get tag(): any { log += "G"; throw "getter"; }
}
function live() { log += "R"; return new Stage(); }
function none(): any { log += "N"; return null; }
function key() { log += "K"; return "tag"; }
function badKey(): any { log += "X"; throw "key"; }
function objectKey(): any { log += "O"; return { toString: () => { log += "C"; return "tag"; } }; }
function fail(): any { log += "S"; throw "sub"; }
function ordinary(): any { log += "B"; return {tag: 0}; }
export function main() {
  log = "";
  let a: any = "";
  let b: any = "";
  let c: any = "";
  let d: any = "";
  try { live()[key()]`a${fail()}`; } catch (e: any) { a = e; }
  try { live()[badKey()]`b${fail()}`; } catch (e: any) { b = e; }
  try { none()[objectKey()]`c${fail()}`; } catch (e: any) { c = e.name; }
  try { ordinary().tag`d${fail()}`; } catch (e: any) { d = e; }
  return [a, b, c, d, log];
}
