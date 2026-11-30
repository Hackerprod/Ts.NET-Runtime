let trace = "";
function key(tag: string, name: string): any {
    trace = trace + tag;
    return { toString: () => { trace = trace + "C"; return name; } };
}
function field(tag: string): any { trace = trace + tag; return undefined; }
function* steps(): any {
    try {
        yield key("A", "x") in {x: field("B")};
        yield "x" in {x: field("S")};
        yield key("D", "missing") in {x: field("E")};
        yield key("F", "valueOf") in {x: field("G")};
    } catch (e: any) {
        yield e.name;
    } finally {
        yield key("H", "x") in {x: field("I")};
    }
}
export function main(): any { return structuredMain(); }
export function structuredMain(): any {
    trace = "";
    const it: any = steps();
    return [it.next().value, trace, it.next().value, trace, it.next().value, trace,
        it.next().value, trace, it.next().value, trace, it.next().done];
}
