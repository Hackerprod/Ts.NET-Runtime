let trace = "";
class Key {
    toString(): string { trace += "K"; return "a"; }
}
export function main(): any {
    trace = "";
    try {
        const k: any = new Key();
        const r = k in {a: undefined};
        return [r, trace];
    } catch (e: any) { return [e.name, trace]; }
}
