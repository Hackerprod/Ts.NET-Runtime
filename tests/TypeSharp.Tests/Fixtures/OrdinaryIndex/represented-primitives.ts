export function main() {
  const target: any = { "0": 1, "1e+21": 2, "1e-7": 3, "1000000000000000000000000000000": 4 };
  return [target[{ toString: () => -0 }], target[{ toString: () => 1e21 }], target[{ toString: () => 1e-7 }], target[{ toString: () => 1000000000000000000000000000000n }]];
}
