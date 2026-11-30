export function main() {
  const obj: any = { hit: 1, keep: 2 };
  const dots: any[] = [delete obj.hit, "hit" in obj, obj.keep];
  const arr = [4, 5];
  const arrays: any[] = [delete arr[0], arr.length, arr[0] == null, arr[1]];
  const known = new Map<any, any>();
  const key: any = { tag: "key" };
  known.set(key, 9);
  const maps: any[] = [known.delete(key), known.has(key), known.size];
  const slot: any = { toString: () => "slot" };
  const other: any = { slot: 3 };
  const read = other[slot];
  other[slot] = 8;
  return [dots, arrays, maps, read, other.slot];
}
