let trace: string = "";
function selector(): "charAt" { trace += "K"; return "charAt"; }
function pack(): any[] { trace += "P"; return [1]; }
function missing(): string | null { trace += "M"; return null; }
function unknown(): string { trace += "U"; return "missing"; }
export function main(): any {
    const s = "ZA";
    let t: string = s;
    const e: any = s;
    const live = s?.[selector()]?.(...pack());
    const nil = missing()?.[selector()]?.(...pack());
    const fn = s[unknown()]?.(...pack());
    const typed = t?.[selector()]?.(...pack());
    const erased = e?.[selector()]?.(...pack());
    const detached: any = s["charAt"];
    const detachedDot: any = s.charAt;
    function bare(f: any): any {
        try { return f(1); } catch (e: any) { return e.name; }
    }
    const own: any = {charAt: (x: number) => "first" + x};
    function replace(): number { trace += "A"; own.charAt = (x: number) => "next" + x; return 2; }
    return [live, nil, fn, typed, erased, bare(detached), bare(detachedDot),
        own[selector()]?.(replace()), own.charAt(3), trace, null];
}
