function tag(p: any) {
  let write = "", remove = "";
  try { p[0] = "bad"; } catch (e: any) { write = e.name; }
  try { delete p.raw[0]; } catch (e: any) { remove = e.name; }
  return [write, remove, p[0], p.raw[0]];
}
export function main() { return tag`keep`; }
