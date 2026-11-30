function* indexed(r: any, k: any): any {
  try {
    yield r[k];
    yield (r[k] = 7);
  } finally {
    yield r?.[k];
  }
}
export function main(): any {
  let log = "";
  let r: any = {x: 1, "TypeSharp.VM.Memory.TsObject": 3};
  let k: any = {toString: () => { log += "K"; return "x"; }};
  let g: any = indexed(r, k);
  return [g.next().value, g.next().value, g.next().value, g.next().done, r.x, log];
}
