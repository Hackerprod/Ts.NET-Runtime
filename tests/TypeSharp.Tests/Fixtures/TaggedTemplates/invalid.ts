function tag(p: any, v: any) {
  return [p.length, p[0], typeof p[1], "1" in p, p[2], p.raw[1], v];
}
export function main() { return tag`good${1}\unicode${2}tail`; }
