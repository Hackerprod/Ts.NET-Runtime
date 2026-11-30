function managed(x: any, y: any): string { return "m"; }
export function main(): any {
  let r: any = String;
  let k: any = "raw";
  let log = "";
  const t: any = {raw:["A","B"]};
  const receiver = (): any => { log += "R"; return r; };
  const key = (): any => { log += "K"; return k; };
  const change = (): any => { log += "A"; r = {raw: managed}; k = "bogus"; t.raw[1] = "Z"; return "X"; };
  const actual = receiver()[key()](t, change());
  return [actual,log];
}
