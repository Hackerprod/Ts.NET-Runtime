const genuine: any = new Date(50);
function nativeControl(): any {
  const native: any = genuine;
  return [native.setTime(8),native.getTime()];
}
export function main(): any {
  class Date {
    setTime(n: number) { return 20 + n; }
  }
  const local = new Date();
  const erased: any = local;
  const direct = local.setTime(2);
  const dynamic = erased.setTime(3);
  return [direct,dynamic,nativeControl()];
}
