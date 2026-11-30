function nativeIndex(o: any, k: any): string {
    try { return (delete o[k]) ? "T" : "F"; } catch { return "X"; }
}
function tag(t: any): string {
    let n = "";
    try { n += (delete t[0]) ? "T" : "F"; } catch { n += "X"; }
    return n;
}
export function main(): any {
    const a: any = [1, 2];
    const b: any = new Uint8Array(2);
    const s: any = new String("abc");
    const p: any = "abc";
    const d: any = new Date(0);
    const r: any = /a/g;
    let cursor = "";
    try { cursor += (delete r.lastIndex) ? "T" : "F"; } catch { cursor += "X"; }
    try { cursor += (delete r["lastIndex"]) ? "T" : "F"; } catch { cursor += "X"; }
    const m: Map<any, int32> = new Map<any, int32>();
    const em: any = m;
    const set: any = new Set();
    let hooks = 0;
    const key: any = { toString: () => { hooks += 1; return "x"; } };
    m.set(key, 2);
    const typed = delete m[key];
    m.set(key, 3);
    const erased = delete em[key];
    const triggered = delete em["size"];
    return [[delete a[0], delete a[0], nativeIndex(b,0), nativeIndex(s,0), nativeIndex(p,0)],
        [delete d.x, delete d["x"], delete set.size, delete set["size"]], cursor, tag`x`,
        [typed, erased, triggered, hooks]];
}
