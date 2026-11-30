let trace = "";
function mark(tag: string, result: any): any {
    return {valueOf: () => { trace += tag; return result; }};
}
export function main(): any {
    const a = new Uint8Array([7,9,7]);
    const d: any = a;
    const result = d.indexOf(7,mark("A","1"));
    return [result,trace];
}
