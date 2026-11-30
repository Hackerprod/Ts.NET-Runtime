export function main(): any {
  let trace = "";
  try { String.raw(["a", "b"], 1); } catch (e: any) { trace += e.name; }
  return [trace, String.raw({raw: ["x", "y"]}, 1)];
}
