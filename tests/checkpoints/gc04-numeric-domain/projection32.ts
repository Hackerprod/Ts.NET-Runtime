export function cases() {
 const s = getJson('{"i":2147483648,"f":2147483648.0,"small":1,"smalld":1.0,"fraction":2147483648.5,"neighbor":2147483649,"nested":[{"i":2147483648}],"zero":-0}');
 const n:any = 2147483648;
 const b:any = 2147483648n;
 const d:any = 2147483648.0;
 const a:any = s.nested[0].i;
 return {
 i_f: s.i === s.f, f_i: s.f === s.i,
 i_n: s.i === n, n_i: n === s.i, f_n: s.f === n, n_f: n === s.f,
 i_d: s.i === d, d_i: d === s.i, f_d: s.f === d, d_f: d === s.f,
 i_b: s.i === b, b_i: b === s.i, f_b: s.f === b, b_f: b === s.f,
 n_b: n === b, b_n: b === n, d_b: d === b, b_d: b === d,
 i_fraction: s.i === s.fraction, fraction_i: s.fraction === s.i,
 i_neighbor: s.i === s.neighbor, neighbor_i: s.neighbor === s.i,
 nested_f: a === s.f, f_nested: s.f === a,
 small: s.small === s.smalld, small_reverse: s.smalld === s.small,
 loose_i_f: s.i == s.f, loose_f_i: s.f == s.i,
 small_direct: s.small === 1, small_direct_reverse: 1 === s.small,
 direct_f_n: s.f === 2147483648, direct_n_f: 2147483648 === s.f,
 same_i: s.i === s.i, same_f: s.f === s.f,
 inequality_i_f: s.i !== s.f, inequality_i_b: s.i !== b,
 negative_zero: (1.0 / s.zero) === -Infinity, zero_strict: s.zero === 0
 };
}
