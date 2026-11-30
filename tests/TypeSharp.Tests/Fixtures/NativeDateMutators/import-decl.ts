export class Date {
  setTime(x: number) { return x + 20; }
}
export function make() { return new Date(); }
export function same(d: Date) { return d.setTime(12); }
