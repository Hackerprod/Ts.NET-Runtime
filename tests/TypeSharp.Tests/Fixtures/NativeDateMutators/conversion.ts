export function main() {
  const d: any = new Date(0);
  let log = "";
  const third = {valueOf: function(){log += "C"; return 1;}};
  const first = {valueOf: function(){log += "A"; return "NaN";}};
  const second = {valueOf: function(){log += "B"; return 2;}};
  function expr(n: string, value: any) { log += n; return value; }
  const r = d.setUTCMinutes(expr("1",first),expr("2",second),expr("3",third),expr("4",third));
  const dateArg: any = new Date(150);
  dateArg.valueOf = function(){return "0x14";};
  const a = d.setTime(dateArg);
  const b = new Date(dateArg).getTime();
  const c = d.setTime(new Uint8Array([42]));
  const e = d.setTime("2000-01-01");
  const f = d.setTime(" \uFEFF0o11\t");
  const g = d.setTime(["7"]);
  return [log,r,a,b,c,e,f,g,d.getTime()];
}
