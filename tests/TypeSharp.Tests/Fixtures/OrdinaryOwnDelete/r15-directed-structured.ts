function* steps(): Generator<any> {
    const value: any = { x: undefined, y: 2, q: 3 };
    const key: any = { toString: () => "y" };
    yield delete value.x;
    yield delete value?.[key];
    yield delete value?.q;
    yield delete value[key];
    yield delete value?.q;
    yield !("x" in value) && !("y" in value) && !("q" in value);
}
export function main(): any {
    const it = steps();
    return [it.next().value, it.next().value, it.next().value, it.next().value, it.next().value, it.next().value];
}
