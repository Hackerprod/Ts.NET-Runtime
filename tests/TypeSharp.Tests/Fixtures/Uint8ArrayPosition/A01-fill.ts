export function main(): string {
    let r: Uint8Array = new Uint8Array([99,1,2,3,4,88]);
    let v: Uint8Array = r.subarray(1,5);
    if (v.fill(263,-3.9,-1.9) !== v) return "fill-view-identity";
    if (r[0] !== 99 || r[1] !== 1 || r[2] !== 7 || r[3] !== 7 || r[4] !== 4 || r[5] !== 88) return "fill-view-bounds";
    if (v[1] !== 7 || v[2] !== 7) return "fill-view-alias";

    let s: Uint8Array = new Uint8Array([98,1,2,3,4,87]);
    let w: Uint8Array = s.subarray(1,5);
    if (w.fill(-1.9,1.9,undefined) !== w) return "fill-undefined-identity";
    if (s[0] !== 98 || s[1] !== 1 || s[2] !== 255 || s[3] !== 255 || s[4] !== 255 || s[5] !== 87) return "fill-negative-byte";
    if (w.fill(9,3,1) !== w) return "fill-reversed-identity";
    if (w.fill(8,2,2) !== w) return "fill-empty-range-identity";
    if (w.fill(6,4294967297.0) !== w) return "fill-large-start-identity";
    if (s[0] !== 98 || s[1] !== 1 || s[2] !== 255 || s[3] !== 255 || s[4] !== 255 || s[5] !== 87) return "fill-noop";

    let b: Uint8Array = new Uint8Array([1,2]);
    if (b.fill(4294967559.9) !== b) return "fill-root-identity";
    if (b[0] !== 7 || b[1] !== 7) return "fill-root-defaults";
    let e: Uint8Array = b.subarray(1,1);
    if (e.fill(9) !== e) return "fill-zero-view-identity";
    if (e.length !== 0 || b[0] !== 7 || b[1] !== 7) return "fill-zero-view";
    return "fill-ok";
}
