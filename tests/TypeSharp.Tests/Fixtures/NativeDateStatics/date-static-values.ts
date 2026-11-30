export function main() {
    const n: any = Date.now;
    const p: any = Date.parse;
    const u: any = Date.UTC;
    const holder = { parse: p, UTC: u };
    const d: any = new Date(0);
    return [typeof n, typeof p, typeof u, n === Date.now, p === Date.parse, u === Date.UTC,
        typeof d.now, typeof d.parse, typeof d.UTC, p("1970-01-01"), holder.parse("1970-01-01"), holder.UTC(1970)];
}
