let trace = "";
export function main() {
    trace = "";
    const key: any = { toString: () => { trace += "C"; return "slot"; } };
    const map = new Map<any, number>();
    map.set(key, 6);
    return [map.get(key), map.has("slot"), trace];
}
