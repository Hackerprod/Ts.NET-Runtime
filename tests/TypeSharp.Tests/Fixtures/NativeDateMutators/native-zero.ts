export function main(): any {
  const d = new Date(12);
  return [d.setTime(-0.25), d.getTime(), d.setUTCFullYear(1970), d.valueOf()];
}
