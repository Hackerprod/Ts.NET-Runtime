export function main() {
  const target: any = { key: 1, "2": 2, "true": 3, "null": 4, "undefined": 5 };
  const write = (target["key"] = 7);
  return [write, target["key"], target[2], target[true], target[null], target[undefined], "key" in target, [7,8][1], "abc"[1]];
}
