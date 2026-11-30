let other: any;
class Switch {
  label = "private-two";
  managed(p: any, n: number) { return [(this === other) as any, this.label, p[0], n]; }
  get tag(): any { return this.managed; }
}
function use(o: Switch) { other = o; return o.tag`z${5}`; }
export function mainB() { const obj = new Switch(); obj.label = "private-two"; return use(obj); }
