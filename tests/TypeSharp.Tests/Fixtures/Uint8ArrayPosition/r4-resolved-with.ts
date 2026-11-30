let trace = "";
function mark(tag: string, result: any): any {
    return {valueOf: () => { trace += tag; return result; }};
}
export function main(): any {
    const a = new Uint8Array([10,20,30]);
    const d: any = a;
    const result = d.with(mark("I",-1),mark("V",-2));
    return [a,result,result===a,trace];
}
