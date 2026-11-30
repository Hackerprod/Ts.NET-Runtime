class C {
  value: number;
  constructor(n: number) { this.value = n; }
  tag(p: string[], n: number): string { return p[0] + this.value + ":" + n; }
}
export function main(): string {
  const a = new C(1); const b = new C(2); let c = a;
  function swap(): number { a.value = 3; c = b; return 4; }
  return (c.tag)`v${swap()}`;
}
