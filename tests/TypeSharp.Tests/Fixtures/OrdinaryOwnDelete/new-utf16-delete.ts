export function newUtf16Delete(): any {
    const o: any = { "a😀z": 1, "a�z": 2, "é": 3, "é": 4 };
    const key: any = { toString: () => "a😀z" };
    const x = delete o[key];
    const y = delete o["é"];
    const z = delete o.missing;
    return [[x,y,z],["a😀z" in o,"a�z" in o,"é" in o,"é" in o]];
}
