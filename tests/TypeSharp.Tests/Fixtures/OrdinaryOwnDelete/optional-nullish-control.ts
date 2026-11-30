let trace = "";
function recv(value: any): any { trace += "R"; return value; }
function key(): any { trace += "K"; return { toString: () => { trace += "C"; return "slot"; } }; }
export function main() {
  trace = "";
  return [delete recv(null)?.[key()], delete recv(undefined)?.[key()], delete recv(null)?.slot, delete recv(undefined)?.slot, trace];
}
