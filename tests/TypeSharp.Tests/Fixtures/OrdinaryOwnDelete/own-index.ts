export function main() {
  const obj: any = { a: 1, empty: undefined, keep: 2 };
  const same: any = obj;
  const before = ["a" in obj, "empty" in obj, "missing" in obj];
  const named: string = "empty";
  const results = [delete obj["a"], delete same[named], delete obj["missing"], delete same["a"]];
  return [before, results, ["a" in obj, "empty" in obj, "missing" in obj, "keep" in obj], [same.a, same.empty, same.keep]];
}
