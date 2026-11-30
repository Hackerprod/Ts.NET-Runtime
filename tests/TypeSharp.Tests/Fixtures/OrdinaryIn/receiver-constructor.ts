let trace = "";
class Object {
    constructor() { trace += "O"; }
}
export function main(): any {
    trace = "";
    const key: any = {toString: () => {trace += "K"; return "x"; }};
    try { const ok = key in {x: 1}; return [ok, trace]; }
    catch (e: any) { return [e.name, e.message, trace]; }
}
