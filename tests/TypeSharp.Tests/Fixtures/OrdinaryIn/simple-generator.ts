function mark(s: string, events: any): any { events.s += s; return undefined; }
function* steps(key: any, trace: any): any {
    yield key in {one: mark("R", trace)};
    yield "one" in {one: mark("L", trace)};
    yield key in {two: mark("S", trace)};
}
export function main(): any {
    const trace: any = {s: ""};
    let hits = 0;
    const key: any = {toString: () => {hits += 1; return "one";}};
    const it: any = steps(key, trace);
    return [it.next().value, trace.s, it.next().value, trace.s, it.next().value, trace.s, hits, it.next().done];
}
