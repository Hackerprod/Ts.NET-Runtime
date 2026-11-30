let trace = "";
function mark(tag: string, result: any): any {
    return {valueOf: () => { trace += tag; return result; }};
}
export function main(): any {
    const a = new Uint8Array([7,9,7]);
    const d: any = a;
    const result = d.lastIndexOf(7,mark("A",2));
    return [result,trace];
}
