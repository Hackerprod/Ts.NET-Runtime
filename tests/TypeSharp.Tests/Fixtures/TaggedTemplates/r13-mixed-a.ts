let last: any;
function ordinary(p: any, n: number) { return [(this === last) as any, this.label, p[0], n]; }
class Switch {
  label = "one";
  choice = false;
  managed(p: any, n: number) { return [(this === last) as any, this.label, p[0], n]; }
  get tag(): any { if (this.choice) return this.managed; return ordinary; }
  set tag(n: any) { this.choice = n; }
}
class Second {
  label = "two";
  set tag(n: any) { this.label = n; }
  get tag(): any { return ordinary; }
}
function use(o: Switch) { last = o; return o.tag`x${7}`; }
function useOther(o: Second) { last = o; return o.tag`y${8}`; }
export function mainA() {
  const obj = new Switch();
  obj.label = "one"; obj.choice = false;
  const first = use(obj);
  obj.choice = true;
  const second = use(obj);
  const other = new Second(); other.label = "two";
  return [first, second, useOther(other)];
}
