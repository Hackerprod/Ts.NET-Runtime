export function main(): any {
  let log = "";
  const hook: any = {toString: () => { log += "L"; return "2"; }};
  const a: any = {0:"A",1:"B",length:[[hook]]};
  return [String.raw({raw:a}, "X"),log];
}
