export function main() {
  const s: any = "p", miss: any = "missing", z: any = -0, huge: any = 1e21, small: any = 1e-7;
  const flag: any = true, n: any = null, u: any = undefined, b: any = 321987654321987654321n;
  const nan: any = 0.0 / 0.0, inf: any = 1.0 / 0.0;
  return [s in {p: undefined}, miss in {p: undefined}, z in {"0": 1}, huge in {"1e+21": 1},
          small in {"1e-7": 1}, flag in {"true": 1}, n in {"null": 1}, u in {"undefined": 1},
          b in {"321987654321987654321": 1}, nan in {"NaN": 1}, inf in {"Infinity": 1}];
}
