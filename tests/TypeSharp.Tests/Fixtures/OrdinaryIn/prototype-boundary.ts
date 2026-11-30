export function main() {
  const key: string = "toString";
  return [key in {}, key in {toString: undefined}];
}
