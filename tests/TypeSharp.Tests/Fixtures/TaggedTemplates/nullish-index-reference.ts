export function main(): string {
  let trace = "";
  const o: any = null;
  function key(): string { trace += "K"; return "tag"; }
  function value(): number { trace += "V"; return 1; }
  try { o[key()]`x${value()}`; } catch (e: any) { trace += e.name; }
  return trace;
}
