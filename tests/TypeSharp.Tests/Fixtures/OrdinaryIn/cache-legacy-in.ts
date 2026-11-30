export function cacheInLegacy(): any {
    const map = new Map<string,number>();
    const value = [0];
    const ordinary = {a: undefined};
    const date = new Date(0);
    return ["a" in ordinary, "missing" in ordinary, "toString" in ordinary, "size" in map,
        "length" in value, "length" in "xy", "a" in 4, "getTime" in date];
}
