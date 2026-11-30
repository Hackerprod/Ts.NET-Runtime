export function main(): any {
  let trace = "";
  const S: any = String;
  const effect = (): string => { trace += "i"; return "X"; };
  S.raw`A${effect()}\n`;
  const actual: any = S.raw;
  return [trace,typeof actual,actual === String.raw,`P${effect()}Q`,trace];
}
