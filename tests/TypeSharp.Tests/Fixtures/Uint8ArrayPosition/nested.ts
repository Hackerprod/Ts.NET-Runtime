export function main(): string {
    let trace: number = 0;
    let arg = (digit: number, value: number): number => { trace = trace * 10 + digit; return value; };
    let r: Uint8Array = new Uint8Array([99,1,2,3,4,5,88]);
    let v: Uint8Array = r.subarray(1,6).subarray(1,4);
    let s: Uint8Array = r.subarray(3,6);
    if (v.fill(arg(1,263),arg(2,1),arg(3,2)) !== v || trace !== 123) return "fill-order";
    if (r[3] !== 7 || s[0] !== 7 || r[2] !== 2 || r[4] !== 4) return "fill-alias";
    trace = 0;
    if (v.copyWithin(arg(1,0),arg(2,1),arg(3,3)) !== v || trace !== 123) return "copy-order";
    if (r[2] !== 7 || r[3] !== 4 || s[0] !== 4 || s[1] !== 4 || r[0] !== 99 || r[1] !== 1 || r[5] !== 5 || r[6] !== 88) return "copy-alias";
    if (v.fill(Number.POSITIVE_INFINITY,undefined,1) !== v || r[2] !== 0 || r[3] !== 4) return "fill-positive-infinity";
    v.fill(Number.NEGATIVE_INFINITY,1,2);
    if (s[0] !== 0 || s[1] !== 4) return "fill-negative-infinity";
    v.fill(NaN,2);
    if (s[1] !== 0 || r[1] !== 1 || r[5] !== 5) return "fill-nan";
    return "nested-ok";
}
