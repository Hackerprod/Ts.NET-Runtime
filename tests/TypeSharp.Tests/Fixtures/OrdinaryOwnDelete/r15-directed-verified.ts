function* deleteSteps(value: any, key: any): any {
    try {
        yield delete value.x;
        yield delete value?.[key];
        yield delete value[key];
    } finally {
        yield delete value?.q;
        yield delete value?.q;
    }
}
export function main(): any {
    const value: any = { x: undefined, y: 2, q: 3 };
    const key: any = { toString: () => "y" };
    const it: any = deleteSteps(value, key);
    return [it.next().value, it.next().value, it.next().value, it.next().value, it.next().value,
        !("x" in value) && !("y" in value) && !("q" in value)];
}
