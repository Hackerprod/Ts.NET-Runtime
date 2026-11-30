export function main() {
  const d = new Date(1000);
  const a: any = d;
  const key = "set" + "Time";
  let trace = "";
  const own = function(n: number) { trace += "O"; return this.getTime() + n; };
  a.setTime = own;
  const p = d.setTime(1);
  const q = a.setTime(2);
  const r = a[key](3);
  function remove() { trace += "X"; delete a.setTime; return 4; }
  const s = a[key](remove());
  const t = d.setTime(5);
  a.setTime = undefined;
  let error = "";
  try { a[key](2); } catch(e) { error = (e as any).name; }
  delete a.setTime;
  const u = a[key](6);
  return [p,q,r,s,t,u,d.getTime(),trace,error];
}
