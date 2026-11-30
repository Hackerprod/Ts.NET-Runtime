function getKey(k: string): any { return { toString: () => k }; }
export function cacheInNew(): any {
    const shared = getKey("a");
    const retained = shared;
    const present = shared in {a: undefined};
    const absent = shared in {b: undefined};
    let caught = false;
    try { const unsupported = getKey("constructor") in {}; }
    catch (e: any) { caught = e.name === "TypeError"; }
    return [present, absent, caught, retained === shared];
}
