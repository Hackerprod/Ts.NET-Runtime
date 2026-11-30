import { Date as Managed, make } from "./import-decl.ts";
export function main() {
  const managed: any = new Managed();
  const fromOtherModule: any = make();
  const native: any = new Date(1);
  const receiver: any = new Date(2);
  const intrinsic = native.setTime;
  receiver.alternate = intrinsic;
  managed.alternate = intrinsic;
  fromOtherModule.alternate = intrinsic;
  let rejects = "";
  try { managed.alternate(7); } catch (e) { rejects += (e as any).name; }
  try { fromOtherModule["alternate"](8); } catch (e) { rejects += (e as any).name; }
  const result = receiver["alternate"](9);
  return [managed.setTime(1),fromOtherModule.setTime(2),result,receiver.getTime(),native.getTime(),rejects];
}
