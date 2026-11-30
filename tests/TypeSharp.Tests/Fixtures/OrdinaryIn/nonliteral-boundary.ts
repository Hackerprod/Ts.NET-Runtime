export function main() {
  const k: any = "ready";
  const target: any = { ready: undefined };
  return k in target;
}
