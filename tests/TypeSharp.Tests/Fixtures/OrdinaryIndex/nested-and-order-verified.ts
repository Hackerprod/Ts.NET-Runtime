let trace = "";
function key(mark: string): any { return { toString: () => { trace += mark; return "slot"; } }; }
function abort(): any { trace += "X"; throw "rhs"; }
export function main() {
    trace = "";
    const leaf: any = { slot: 7, "TypeSharp.VM.Memory.TsObject": 20 };
    const keys: any = { slot: key("Q"), "TypeSharp.VM.Memory.TsObject": key("S") };
    const callbacks: any = { slot: (x: any) => x + 1, "TypeSharp.VM.Memory.TsObject": (x: any) => x + 2 };
    const chosen: any = callbacks[keys[key("I")]](leaf[key("A")]);
    const missing: any = undefined;
    const skipped = missing?.[key("N")];
    let cause: any;
    try { leaf[key("W")] = abort(); } catch (e) { cause = e; }
    let live: any = {};
    live = { toString: () => {
        trace += "T";
        live.valueOf = () => { trace += "V"; return "slot"; };
        return {};
    }, valueOf: () => { trace += "Z"; return "unused"; } };
    const first = leaf[live];
    live.toString = () => { trace += "U"; return "TypeSharp.VM.Memory.TsObject"; };
    const second = leaf[live];
    return [chosen, skipped, cause, first, second, leaf.slot, leaf["TypeSharp.VM.Memory.TsObject"], trace];
}
