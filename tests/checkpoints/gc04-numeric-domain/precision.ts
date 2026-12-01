export function cases() {
 const n:any = 9007199254740993;
 const e:any = 9007199254740992.0;
 const upper:any = 9007199254740995;
 const low:any = 0x20000000000001;
 const negzero:any = -0;
 const p:any = 9223372036854775808;
 return {
  decimal_half_even_down: n === e,
  decimal_half_even_up: upper === 9007199254740996.0,
  radix_half_even: low === e,
  number_vs_exact_bigint: n === 9007199254740993n,
  large_magnitude: p === 9223372036854775808.0,
  bigint_gt_width_ne: 18446744073709551616n !== 0n,
  bigint_negative_ne: BigInt("-18446744073709551616") !== 0n,
  negative_zero: (1.0 / negzero) === -Infinity,
  distinct_nan: NaN === (0.0 / 0.0)
 };
}
