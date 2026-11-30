class UnprovenKey {
    toString(): string { return "a"; }
}
export function main(): any {
    let signal = "";
    let original: any = { a: 1, b: 2, keep: 3 };
    const before = original;
    let attempts = 0;
    const token: any = { token: 9 };
    let key: any;
    key = { toString: () => {
        signal += "C";
        attempts += 1;
        if (attempts === 1) throw token;
        original = { a: 42 };
        key = { toString: () => "keep" };
        const other: any = { one: 1 };
        const inner: any = { toString: () => { signal += "I"; return "one"; } };
        if ((delete other[inner]) && !("one" in other)) signal += "D";
        return "a";
    }, valueOf: () => { signal += "V"; return "b"; } };
    let same = false;
    try { delete original[key]; } catch (e) { same = e === token; }
    const had = "a" in before;
    const retry = delete original[key];
    const impossible: any = new UnprovenKey();
    const blocked = delete before[impossible];
    const wrapped = delete before[({ toString: () => { signal += "W"; return "b"; } } as any)]!;
    return [[same, had, retry, blocked, wrapped], ["a" in before, "a" in original, "b" in before, before.keep], signal];
}
