export function main() {
  const target: any = { "0": 1, "1e+21": 2, "1e-7": 3, "1000000000000000000000000000000": 4,
                        "true": 5, "null": 6, "undefined": 7, "NaN": 8, "Infinity": 9 };
  const results = [delete target[-0], delete target[1e21], delete target[1e-7],
    delete target[1000000000000000000000000000000n], delete target[true], delete target[null], delete target[undefined],
    delete target[NaN], delete target[Infinity]];
  return [results, ["0" in target, "1e+21" in target, "1e-7" in target, "1000000000000000000000000000000" in target,
                    "true" in target, "null" in target, "undefined" in target, "NaN" in target, "Infinity" in target]];
}
