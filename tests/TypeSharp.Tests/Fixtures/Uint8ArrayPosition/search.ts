export function main(): string {
    let r: Uint8Array = new Uint8Array([99,7,0,7,3,88]);
    let v: Uint8Array = r.subarray(1,5);
    let e: Uint8Array = r.subarray(1,1);
    if (v.at(-1.9) !== 3 || v.at(1.9) !== 0 || v.at(-4) !== 7 || v.at(4) !== undefined || v.at(-5) !== undefined) return "at-boundary";
    if (e.at(0) !== undefined || v.at(4294967297.0) !== undefined || v.at(-4294967297.0) !== undefined) return "at-wide-empty";
    if (v.at(NaN) !== 7 || v.at(Number.POSITIVE_INFINITY) !== undefined || v.at(Number.NEGATIVE_INFINITY) !== undefined) return "at-nonfinite";
    if (v.includes(99) || v.includes(88) || !v.includes(-0,undefined) || e.includes(7)) return "includes-window";
    if (!v.includes(7,-4294967297.0) || v.includes(7,4294967297.0) || !v.includes(7,-2.9)) return "includes-bounds";
    if (v.includes(263) || v.includes(7.9) || v.includes(-249) || v.includes(NaN) || v.includes(Number.POSITIVE_INFINITY)) return "includes-needle";
    if (v.indexOf(7,-2.9) !== 2 || v.indexOf(7,-4294967297.0) !== 0 || v.indexOf(7,4294967297.0) !== -1) return "index-bounds";
    if (v.indexOf(7,undefined) !== 0 || v.indexOf(7,NaN) !== 0 || v.indexOf(7,Number.NEGATIVE_INFINITY) !== 0 || v.indexOf(7,Number.POSITIVE_INFINITY) !== -1) return "index-default";
    if (v.indexOf(7.9) !== -1 || v.indexOf(263) !== -1 || v.indexOf(88) !== -1 || v.indexOf(-0) !== 1 || e.indexOf(7) !== -1) return "index-needle";
    if (v.lastIndexOf(7) !== 2 || v.lastIndexOf(7,undefined) !== 0 || v.lastIndexOf(7,NaN) !== 0) return "last-default";
    if (v.lastIndexOf(7,-4) !== 0 || v.lastIndexOf(7,-5) !== -1 || v.lastIndexOf(7,-2.9) !== 2 || v.lastIndexOf(7,1.9) !== 0) return "last-boundary";
    if (v.lastIndexOf(7,4294967297.0) !== 2 || v.lastIndexOf(7,-4294967297.0) !== -1 || v.lastIndexOf(7,Number.POSITIVE_INFINITY) !== 2 || v.lastIndexOf(7,Number.NEGATIVE_INFINITY) !== -1) return "last-wide";
    if (v.lastIndexOf(263) !== -1 || v.lastIndexOf(7.9) !== -1 || v.lastIndexOf(99) !== -1 || v.lastIndexOf(0) !== 1 || e.lastIndexOf(7) !== -1) return "last-needle";
    return "search-ok";
}
