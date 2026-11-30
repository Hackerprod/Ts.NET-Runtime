export function setup(): number {
  return new Uint8Array(4096).length;
}
export function main(): any {
  const d: any = new Date(5);
  return d.setTime(new Uint8Array(4096));
}
