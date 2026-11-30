class Date {
  setTime(n: number) { return 100 + n; }
}
export function makeOldLexical(): any { return new Date(31); }
export function oldLexicalMain(): any {
  const d = new Date(31);
  const erased: any = d;
  return [d.setTime(2),erased.setTime(3),erased.getTime(),Number(erased)];
}
