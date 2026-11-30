export function main() {
  const d: any = new Date(NaN);
  let trace = "";
  const a = {valueOf:function(){trace += "A"; return NaN;}};
  const b = {valueOf:function(){trace += "B"; d.setTime(777); return 0;}};
  const c = {valueOf:function(){trace += "C"; throw 12;}};
  const r = d.setUTCHours(a,b,0);
  const after = d.getTime();
  let error = 0;
  try { d.setUTCHours(a,b,c); } catch(e) { error = e as number; }
  return [trace,r,after,error,d.getTime()];
}
