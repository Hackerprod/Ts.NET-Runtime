export function main(): any {
  class Date {
    setTime(n: number) { return 20 + n; }
  }
  const d = new Date();
  const e: any = d;
  return [d.setTime(2),e.setTime(3)];
}
