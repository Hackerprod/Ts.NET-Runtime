function tag(parts: any, a: any, b: any) {
  return [parts.length, parts[0], parts[1], parts[2], parts.raw[0], parts.raw[1], parts.raw[2], typeof a, a, b];
}
export function main() { return tag`\n${7}\t${false}`; }
