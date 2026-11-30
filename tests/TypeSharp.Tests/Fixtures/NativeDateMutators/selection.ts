export function main() {
  const d = new Date(0);
  const alias: any = d;
  const intrinsic = alias.setTime;
  let trace = "";
  function change() { trace += "A"; alias.setTime = function (n: number) { trace += "S"; return n + 50; }; return 12; }
  const one = d.setTime(change());
  const two = d.setTime(3);
  delete alias.setTime;
  const three = alias["setTime"](change());
  const four = alias["setTime"](4);
  delete alias.setTime;
  const same = intrinsic === (new Date(5) as any)["setTime"];
  const distinct = intrinsic !== alias.setUTCDate;
  const receiver: any = { f: intrinsic };
  let caught = "";
  let converted = "";
  const arg = { valueOf: function () { converted += "X"; return 1; }};
  try { receiver.f(arg); } catch (e) { caught += (e as any).name; }
  try { intrinsic(arg); } catch (e) { caught += (e as any).name; }
  return [one,two,three,four,d.getTime(),trace,same,distinct,caught,converted];
}
