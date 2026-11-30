export function main(): string {
    let r: Uint8Array = new Uint8Array([99,1,2,3,4,88]);
    let v: Uint8Array = r.subarray(1,5);
    if (v.copyWithin(1.9,0,3.9) !== v) return "copy-right-identity";
    if (r[0] !== 99 || r[1] !== 1 || r[2] !== 1 || r[3] !== 2 || r[4] !== 3 || r[5] !== 88) return "copy-right-bounds";
    if (v[1] !== 1 || v[2] !== 2 || v[3] !== 3) return "copy-view-alias";

    let b: Uint8Array = new Uint8Array([1,2,3,4]);
    if (b.copyWithin(0,1) !== b) return "copy-left-identity";
    if (b[0] !== 2 || b[1] !== 3 || b[2] !== 4 || b[3] !== 4) return "copy-left-default-end";

    let s: Uint8Array = new Uint8Array([98,1,2,3,4,87]);
    let w: Uint8Array = s.subarray(1,5);
    if (w.copyWithin(-2.9,-4294967297.0,-1.9) !== w) return "copy-negative-identity";
    if (s[0] !== 98 || s[1] !== 1 || s[2] !== 2 || s[3] !== 1 || s[4] !== 2 || s[5] !== 87) return "copy-clamp-short-destination";
    if (w.copyWithin(0,3,1) !== w) return "copy-reversed-identity";
    if (w.copyWithin(0,2,2) !== w) return "copy-empty-range-identity";
    if (w.copyWithin(4294967297.0,0) !== w) return "copy-large-target-identity";
    if (s[0] !== 98 || s[1] !== 1 || s[2] !== 2 || s[3] !== 1 || s[4] !== 2 || s[5] !== 87) return "copy-noop";

    let t: Uint8Array = new Uint8Array([97,1,2,3,4,86]);
    let x: Uint8Array = t.subarray(1,5);
    if (x.copyWithin(0,1,undefined) !== x) return "copy-undefined-identity";
    if (t[0] !== 97 || t[1] !== 2 || t[2] !== 3 || t[3] !== 4 || t[4] !== 4 || t[5] !== 86) return "copy-undefined-end";
    let e: Uint8Array = x.subarray(1,1);
    if (e.copyWithin(0,0) !== e) return "copy-zero-view-identity";
    if (e.length !== 0 || t[0] !== 97 || t[1] !== 2 || t[2] !== 3 || t[3] !== 4 || t[4] !== 4 || t[5] !== 86) return "copy-zero-view";
    return "copy-within-ok";
}
