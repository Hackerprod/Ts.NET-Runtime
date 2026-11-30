export function main() {
  const a: any = new Date(0);
  const b: any = new Date(0);
  const h = 1e21 + 131072;
  const positive = a.setUTCHours(h,-60*h,0,7);
  const negative = b.setUTCHours(-h,60*h,0,7);
  const c: any = new Date(0);
  const d: any = new Date(0);
  const civil1 = c.setUTCFullYear(300000,0,-108853221);
  const civil2 = d.setUTCFullYear(2000000,0,-729765471);
  return [positive,negative,civil1,civil2];
}
