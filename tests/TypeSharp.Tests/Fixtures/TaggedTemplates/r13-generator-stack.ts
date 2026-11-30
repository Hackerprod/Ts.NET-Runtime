class Box {
  label = "gen";
  tag(p: any, n: number) { return [this.label, p[0], n]; }
}
function* produce(obj: Box, choice: boolean) {
  try { yield obj.tag`x${choice ? 3 : 4}`; }
  finally { yield "end"; }
}
export function main() {
  const iterator = produce(new Box(), true);
  return [iterator.next().value, iterator.next().value];
}
