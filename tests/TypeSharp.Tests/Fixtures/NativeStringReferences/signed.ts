function onPrimitive(s: string): string { return s["charAt"](1); }
function onSingletonSelector(): string {
    const k: "charAt" = "charAt";
    const s = "AB";
    return s[k](1);
}
function numeric(s: string): number { return s["charCodeAt"](1) + s["indexOf"]("B"); }
function booleanResult(s: string): boolean { return s["includes"]("B"); }
function pieces(): string[] { return "A.B"["split"]("."); }
function optional(): string | undefined {
    const key: "charAt" = "charAt";
    return "AB"[key]?.(1);
}
export function main(): any {
    return [onPrimitive("AB"), onSingletonSelector(), numeric("AB"), booleanResult("AB"), pieces(), optional()];
}
