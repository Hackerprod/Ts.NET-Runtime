export function main() {
  const d: any = new Date("bad");
  const e: any = new Date(0);
  return [d.setUTCMonth(4), d.setUTCDate(4), d.setUTCHours(4), d.setUTCMinutes(4),
      d.setUTCSeconds(4), d.setUTCMilliseconds(4), d.setUTCFullYear(0), d.toISOString(),
      e.setTime(8640000000000001), e.getTime(), e.setTime(-8640000000000000), e.toISOString(),
      e.setTime(-1.9), e.getTime(), e.setUTCSeconds(2, undefined), e.getTime()];
}
