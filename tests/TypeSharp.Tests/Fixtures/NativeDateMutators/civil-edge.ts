export function main() {
  const lo = -8640000000000000, hi = 8640000000000000;
  const d: any = new Date(lo);
  function date(seed: any, day: number) { d.setTime(seed); return d.setUTCDate(day); }
  function month(seed: any, m: number, day: number) { d.setTime(seed); return d.setUTCMonth(m,day); }
  function year(seed: any, y: number, m: number, day: number) { d.setTime(seed); return d.setUTCFullYear(y,m,day); }
  const l = [d.setTime(lo),d.setTime(lo+1),d.setTime(lo-1),date(lo,20),date(lo,21),date(lo,19),month(lo,3,20),month(lo,3,21),month(lo,3,19),year(lo,-271821,3,20),year(lo,-271821,3,21),year(lo,-271821,3,19)];
  const u = [d.setTime(hi),d.setTime(hi-1),d.setTime(hi+1),date(hi,13),date(hi,12),date(hi,14),month(hi,8,13),month(hi,8,12),month(hi,8,14),year(hi,275760,8,13),year(hi,275760,8,12),year(hi,275760,8,14)];
  return [l,u,year(0,-271821,2,51),year(0,275760,9,-17)];
}
