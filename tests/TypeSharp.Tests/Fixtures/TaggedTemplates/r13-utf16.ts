class Box {
  tag(p: any) { return p; }
}
function run(o: Box) { return o.tag`🙂\uD800|${0}\uDC00`; }
export function utf() { return run(new Box()); }
