let trace = "";
function key(): any { trace += "K"; return {toString: () => { trace += "C"; return "absent"; }}; }
function nonobject(): any { trace += "R"; return 1; }
export function main() {
  trace = "";
  let err: any;
  try { const ignore = key() in nonobject(); } catch(e: any) { err = e.name; }
  return [err, trace];
}
