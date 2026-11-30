export function main() {
  const date: any = new Date(8);
  const alias = date;
  const before = new Date(date);
  const t0 = date.getTime();
  const j0 = JSON.stringify([date]);
  const x = date.setTime(12345);
  const t1 = alias.getTime();
  const j1 = JSON.stringify([alias]);
  const after = new Date(date);
  const b1 = Number(date);
  date.setTime(NaN);
  const t2 = alias.valueOf();
  const j2 = JSON.stringify([alias]);
  let err = "";
  try { alias.toISOString(); } catch (e) { err = (e as any).name; }
  return [t0,j0,x,t1,j1,before.getTime(),after.getTime(),b1,t2,j2,err,typeof alias.setUTCMonth];
}
