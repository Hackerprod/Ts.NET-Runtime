export function main() {
  function chars(s: string) {
    const a: number[] = [];
    for (let i = 0; i < s.length; i++) a.push(s.charCodeAt(i));
    return a;
  }
  function range(x: any) {
    try { String.fromCodePoint(x); return "accepted"; }
    catch(e: any) { return e.name; }
  }
  const a = String.fromCharCode(65, 0, 0xd800, 0xdc00, 0xfffe, -65.9, 65.9, 4294967296.0, 4294967297.0, 1099511627777.0, -0);
  const b = String.fromCodePoint(0xdfff, 0xdbff, 0x10000, 0x10ffff);
  const p = String.fromCharCode(true as any, false as any, null as any, undefined as any, "66" as any, "0x43" as any, "invalid" as any);
  return [typeof String.fromCharCode(), typeof String.fromCodePoint(), chars(a), chars(b), b.codePointAt(2), b.codePointAt(4), chars(p), range(-0.5)];
}
