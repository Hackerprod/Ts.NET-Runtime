export function main() {
  const d: any = new Date("2000-02-29T03:04:05.006Z");
  const t = d.setUTCMilliseconds(1);
  return [t, d.getTime(), d.toISOString()];
}
