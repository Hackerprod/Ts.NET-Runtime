export function main(): string {
    let v: Uint8Array = new Uint8Array([10,20,30]);
    let c: Uint8Array = v.with(-1,258) ?? v;
    if (c === v || c[0] !== 10 || c[1] !== 20 || c[2] !== 2 || v[2] !== 30) return "with-direct-mismatch";
    return "with-direct-ok";
}
