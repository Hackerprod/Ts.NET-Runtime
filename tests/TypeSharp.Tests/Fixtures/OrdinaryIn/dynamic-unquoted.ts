export function main() {
  const lower: string = "1e+21", upper: string = "1E+21", integer: string = "1";
  return [lower in {1e21: 1}, upper in {1e21: 1}, integer in {1: 1}];
}
