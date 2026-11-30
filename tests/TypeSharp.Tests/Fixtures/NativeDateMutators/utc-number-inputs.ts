export function main() {
  const d: any = new Date(0);
  let big = "";
  const a = [d.setTime("01"),d.setTime("0x10"),d.setTime(null),d.setTime(false),d.setTime(true),d.setTime([7]),
      d.setTime(8640000000000000),d.toISOString(),d.setUTCMilliseconds(1),d.getTime()];
  try { d.setTime(1n); } catch (e) { big = (e as any).name; }
  return [a,big];
}
