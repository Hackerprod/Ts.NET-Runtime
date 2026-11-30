function tag(p: any) { return [p[0], p.raw[0]]; }
export function main() { return tag`\x41\u0042\u{1F600}\0\b\f\v\q`; }
