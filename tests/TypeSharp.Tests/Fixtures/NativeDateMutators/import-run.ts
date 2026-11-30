import { Date as Managed, make, same } from "./import-decl.ts";
export function main() {
  const d = new Managed();
  const alias: any = d;
  const h = make();
  const global = new Date(0);
  return [d.setTime(2),alias.setTime(3),h.setTime(4),same(h),global.getTime()];
}
