export function main() {
  const lower: string = "1e+21", upper: string = "1E+21";
  const numeric: any = 1e21;
  return [lower in {"1e+21": undefined}, upper in {"1e+21": undefined},
          lower in {"1E+21": undefined}, upper in {"1E+21": undefined},
          numeric in {"1e+21": undefined}, numeric in {"1E+21": undefined}];
}
