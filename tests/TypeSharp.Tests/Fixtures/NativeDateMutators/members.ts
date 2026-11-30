export function main() {
  const a: any = new Date(1);
  const b: any = new Date(2);
  const set = a.setUTCSeconds;
  b.go = set;
  const r = b.go(3,4);
  let trace = "";
  a.setTime = 99;
  try { a.setTime(5); } catch (e) { trace += (e as any).name; }
  delete a.setTime;
  a.setTime = function(n: number) { return this.getTime() + n; };
  const s = a["setTime"](5);
  const t = (a as Date).setTime(6);
  const q: any = {setTime:function(n: number){return n + 30;}};
  return [r,b.getTime(),a.getTime(),trace,s,t,q.setTime(4)];
}
