export function main() {
  let count = 0;
  function arg() { count++; return 65; }
  const root: any = String;
  const a = String?.fromCharCode(arg());
  const b = String.fromCodePoint?.(arg());
  const c = root.fromCharCode?.(...[66]);
  return [a,b,c,count];
}
