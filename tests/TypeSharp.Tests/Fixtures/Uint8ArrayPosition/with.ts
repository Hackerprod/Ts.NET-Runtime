function nameOf(e: any): string { return e.name; }
function invalid(v: Uint8Array, index: number): string {
    try { v.with(index, 258); }
    catch (e) { return nameOf(e); }
    return "no-throw";
}
export function copyResult(): Uint8Array {
    let v: Uint8Array = new Uint8Array([10,20,30]).subarray(1);
    return v.with(-1.9,258) ?? v;
}
export function main(): string {
    let r: Uint8Array = new Uint8Array([99,10,20,30,88]);
    let v: Uint8Array = r.subarray(1,4);
    let trace: number = 0;
    let arg = (digit: number, value: number): number => { trace = trace * 10 + digit; return value; };
    let c: Uint8Array = v.with(arg(1,-1.9),arg(2,258)) ?? v;
    if (trace !== 12 || c === v || c.length !== 3 || c[0] !== 10 || c[1] !== 20 || c[2] !== 2) return "with-copy";
    if (v[2] !== 30 || r[3] !== 30) return "with-source";
    c[0] = 77;
    if (v[0] !== 10 || r[1] !== 10) return "with-result-alias";
    r[2] = 55;
    if (v[1] !== 55 || c[1] !== 20 || r[0] !== 99 || r[4] !== 88) return "with-root-alias";
    let n: Uint8Array = v.with(0,NaN) ?? v;
    if (n[0] !== 0 || v[0] !== 10) return "with-nan";
    if (invalid(v,3) !== "RangeError" || invalid(v,-4) !== "RangeError") return "with-boundary-name";
    if (invalid(v,4294967297.0) !== "RangeError" || invalid(v,-4294967297.0) !== "RangeError") return "with-wide-name";
    if (invalid(v,Number.POSITIVE_INFINITY) !== "RangeError" || invalid(v,Number.NEGATIVE_INFINITY) !== "RangeError") return "with-infinite-name";
    let e: Uint8Array = v.subarray(1,1);
    if (invalid(e,0) !== "RangeError") return "with-empty-name";
    return "with-ok";
}
