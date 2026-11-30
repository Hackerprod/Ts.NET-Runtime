export function main(): string {
    let r: Uint8Array = new Uint8Array([99,7,0,7,3,88]);
    let v: Uint8Array = r.subarray(1,5);
    let c: Uint8Array = v.slice(1,4);
    let d: Uint8Array = v.toReversed();
    if (v[0] !== 7 || v[1] !== 0 || v[2] !== 7 || v[3] !== 3) return "control-copies-not-mutating";
    let result: any = v.set([12],1);
    if (result !== undefined) return "control-set-undefined";
    if (r[2] !== 12 || v[1] !== 12) return "control-set-live";
    let q: Uint8Array = v.reverse();
    if (q !== v) return "control-reverse-identity";
    if (r[0] !== 99 || r[1] !== 3 || r[2] !== 7 || r[3] !== 12 || r[4] !== 7 || r[5] !== 88) return "control-reverse-backing";
    if (c[0] !== 0 || c[1] !== 7 || c[2] !== 3 || c.length !== 3) return "control-slice-copy";
    if (d[0] !== 3 || d[1] !== 7 || d[2] !== 0 || d[3] !== 7 || d.length !== 4) return "control-reversed-copy";
    if (v.at(-2.9) !== 12 || v.at(4) !== undefined) return "control-at-relative";
    if (v.includes(12,1) !== true || v.includes(99) !== false) return "control-includes";
    if (v.indexOf(7,2) !== 3) return "control-index-of";
    if (v.lastIndexOf(7,2) !== 1) return "control-last-index-of";
    if (v.length !== 4 || v.byteLength !== 4) return "control-view-lengths";
    return "represented-ok";
}
