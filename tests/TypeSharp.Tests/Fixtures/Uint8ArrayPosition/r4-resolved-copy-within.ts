let trace = "";
function mark(tag: string, result: any): any {
    return {valueOf: () => { trace += tag; return result; }};
}
export function main(): any {
    const a = new Uint8Array([10,20,30,40]);
    const d: any = a;
    const result = d.copyWithin(mark("T",1),mark("S",2),mark("E",3));
    return [a,result,result===a,trace];
}
