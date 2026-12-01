export function cases() {
 const n:any = 2147483648;
 const f:any = 2147483648.0;
 const b:any = 2147483648n;
 const i:any = readFixed();
 const u:any = readUnsigned();
 const h:number = readFixed();
 const x:any = h;
 const nan:any = NaN;
 const z:any = -0.0;
 return {
  ordinary_dynamic_nf: n === f, ordinary_dynamic_fn: f === n,
  ordinary_dynamic_nb: n === b, ordinary_dynamic_bn: b === n,
  ordinary_dynamic_not: n !== f,
  ordinary_static_nb: 2147483648 === 2147483648n,
  ordinary_static_bn: 2147483648n === 2147483648,
  ordinary_static_nf: 2147483648 === 2147483648.0,
  width_fixed_bigint: i === b, width_bigint_fixed: b === i,
  width_unsigned_bigint: u === b, width_unsigned_number: u === f,
  annotation_forward: h === 2147483648.0,
  annotation_reverse: 2147483648.0 === h,
  annotation_escaped: x === f, annotation_inequality: h !== 2147483648.0,
  ieee_same_nan: nan === nan, ieee_zero: z === 0, ieee_infinity: Infinity === Infinity,
  loose_float_number: f == n
 };
}
