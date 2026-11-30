let trace = "";
function recv(value: any): any { trace += "R"; return value; }
function key(): any { trace += "K"; return { toString: () => { trace += "C"; return "slot"; } }; }
export function main() {
  const obj: any = { slot: 1, other: 2 };
  const n = delete recv(null)?.[key()];
  const u = delete recv(undefined)?.[key()];
  const h = delete recv(obj)?.[key()];
  const p = delete recv(obj)?.["other"];
  const d = delete recv(null)?.slot;
  return [n,u,h,p,d,"slot" in obj,"other" in obj,trace];
}
