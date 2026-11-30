export function main(): string {
    let r: Uint8Array = new Uint8Array([99,10,20,30,88]);
    let v: Uint8Array = r.subarray(1,4);
    let s: Uint8Array = v.slice();
    let t: Uint8Array = v.toReversed();
    let ret: any = v.set([42],1);
    if (ret !== undefined || r[2] !== 42 || v[1] !== 42) return "set";
    if (v.reverse() !== v || r[1] !== 30 || r[3] !== 10) return "reverse";
    if (r[0] !== 99 || r[4] !== 88 || v.length !== 3 || v.byteLength !== 3) return "window";
    if (s[0] !== 10 || s[1] !== 20 || t[0] !== 30 || t[1] !== 20) return "copies";
    s[0] = 8; t[0] = 9;
    if (r[1] !== 30 || r[3] !== 10) return "copy-alias";
    return "incumbent-ok";
}
