export function main() {
  const a: any = new Date(0);
  const b: any = new Date("bad");
  const c: any = new Date(1000);
  let trace = "";
  const first = { valueOf: function () { trace += "A"; return undefined; } };
  const next = { valueOf: function () { trace += "B"; return "2"; } };
  const spare = { valueOf: function () { trace += "Z"; return 99; } };
  const change = { valueOf: function () { trace += "C"; c.setTime(100000); return 1; } };
  return [a.setUTCHours(first,next), b.setUTCSeconds(first,next,spare), c.setUTCMilliseconds(change,spare), c.getTime(),
    a.setTime(), a.getTime(), trace];
}
