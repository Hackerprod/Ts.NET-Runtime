async function change(d: any, state: any): Promise<number> {
  state.trace += "A";
  d.applyTime = function (n: number): number { return n + 90; };
  return 12;
}
export async function main(): Promise<string> {
  const d: any = new Date(55);
  const state: any = { trace: "" };
  function receiver(): any { state.trace += "R"; return d; }
  function key(): string { state.trace += "K"; return "applyTime"; }
  d.applyTime = d.setTime;
  const one = receiver()[key()](await change(d,state));
  const two = receiver()[key()](3);
  return JSON.stringify([one,two,d.getTime(),state.trace]);
}
