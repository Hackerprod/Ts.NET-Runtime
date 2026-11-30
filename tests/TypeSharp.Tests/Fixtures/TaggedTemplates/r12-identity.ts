export function main() {
  let first: any = null;
  let raw: any = null;
  function call(fn: any) {
    const holder: any = { label: "site", invoke: fn };
    return (holder["invoke"])`x\n${3}`;
  }
  function a(p: any, n: any) {
    first = p;
    raw = p.raw;
    return [this.label, p[0], raw[0], n];
  }
  function b(p: any, n: any) {
    return [this?.label, p === first, p.raw === raw, n];
  }
  const group = call(a);
  const same = call(b);
  const obj: any = { invoke: b };
  const other = (obj.invoke)`x\n${3}`;
  function withArrow() {
    const arrow = (p: any) => [this === undefined, p[0]];
    const holder: any = { invoke: arrow };
    return holder.invoke`z`;
  }
  // Detached lookup retains no receiver, whereas the explicitly grouped
  // reference does. Use a separate observer that accepts undefined.
  function read(p: any) { return [this === undefined, p[0]]; }
  const alt: any = { read };
  const named = alt.read;
  return [group, same, [other[1], other[2]], named`d`, withArrow()];
}
