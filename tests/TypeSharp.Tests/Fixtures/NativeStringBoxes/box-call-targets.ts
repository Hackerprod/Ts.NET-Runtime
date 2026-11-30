export function main(): any {
    const box: any = new String("Q");
    let trace = "";
    let names = "";
    const arg = () => { trace += "a"; return 0; };
    try { box.missing(arg()); } catch (e) { trace += "m"; names += (e as any).name; }
    box.extra = undefined;
    try { box.extra(arg()); } catch (e) { trace += "u"; names += (e as any).name; }
    box.extra = 0;
    try { box.extra(arg()); } catch (e) { trace += "n"; names += (e as any).name; }
    box.extra = undefined;
    box.extra?.(arg());
    box.missing?.(arg());
    return [trace, names];
}
