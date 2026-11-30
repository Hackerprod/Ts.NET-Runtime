export function main(): any {
  const d = new Date(4507);
  const a: any = d;
  const source: any = new Date(50);
  const typedReference: (time: number) => number = d.setTime;
  const identical = typedReference === source.setTime;
  const sourceTime = source.getTime();
  let trace = "";
  function value() { trace += "A"; return 8; }
  function recv(): any { trace += "R"; return a; }
  function key(): string { trace += "K"; return "borrowed"; }
  function replace(): number { trace += "X"; a.borrowed = function (n: number) { return n + 90; }; return 7; }
  function site(o: any, n: number): any { return o.setTime(n); }
  a.borrowed = source.setTime;
  const earlyDot = recv().borrowed(replace());
  const lateDot = recv().borrowed(value());
  a.borrowed = source.setTime;
  const earlyIndex = recv()[key()](replace());
  const lateIndex = recv()[key()](value());
  a.setTime = undefined;
  const skipped = a.setTime?.(value());
  a.setTime = false;
  let error = "";
  try { a.setTime(value()); } catch (e) { error = (e as any).name; }
  delete a.setTime;
  let unbound = "";
  try { typedReference(value()); } catch (e) { unbound = (e as any).name; }
  const plain: any = { setTime: function (n: number) { return 100 + n; } };
  const outputs = [site(plain, 5), site(a, 10), site(plain, 6), site(a, 11)];
  a.borrowed = source.setTime;
  const sameValue = a["borrowed"] === typedReference;
  const zero = a.setTime(-0.4);
  return [identical,sourceTime,earlyDot,lateDot,earlyIndex,lateIndex,skipped,error,unbound,outputs,sameValue,zero,a.getTime(),source.getTime(),trace];
}
