class Date {
  setTime(x: number) { return x + 20; }
}
export function main() {
  const d = new Date(4);
  const e: any = d;
  let tag = "";
  try { tag = "" + e.getTime(); } catch(e) { tag = (e as any).name; }
  return [d.setTime(2),e.setTime(3),tag];
}
