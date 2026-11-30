export function main() {
  const obj = { slot: 1, keep: 2 };
  const name: string = "slot";
  const deleted = delete obj[name];
  return [deleted, "slot" in obj, "keep" in obj];
}
