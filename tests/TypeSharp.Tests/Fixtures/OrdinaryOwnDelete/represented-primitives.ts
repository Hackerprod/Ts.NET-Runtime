export function main() {
  const target: any = { "0": 1, "1e+21": 2, "1e-7": 3, "1000000000000000000000000000000": 4 };
  const result = [delete target[{ toString: () => -0 }], delete target[{ toString: () => 1e21 }],
    delete target[{ toString: () => 1e-7 }], delete target[{ toString: () => 1000000000000000000000000000000n }]];
  return [result, ["0" in target, "1e+21" in target, "1e-7" in target, "1000000000000000000000000000000" in target]];
}
