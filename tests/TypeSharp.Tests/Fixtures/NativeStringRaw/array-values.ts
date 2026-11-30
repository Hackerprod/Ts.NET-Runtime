export function main(): any {
  let log = "";
  const write = (v: string): any => ({ toString: () => { log += v; return v; } });
  const left: any[] = [write("L"), "hole", null];
  delete left[1];
  const cycle: any[] = [];
  cycle.push(cycle);
  left.push(cycle);
  const mid: any[] = [[write("M")], undefined];
  return [String.raw({raw:[left,write("R")]}, mid),log];
}
