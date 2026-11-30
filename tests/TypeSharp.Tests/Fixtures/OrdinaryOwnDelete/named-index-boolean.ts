export function main() {
  const a: any = { x: undefined };
  const b: any = { x: undefined };
  const dd = [delete a.y, delete a.x, delete a.x, "x" in a];
  const ii = [delete b["y"], delete b["x"], delete b["x"], "x" in b];
  return [dd, ii];
}
