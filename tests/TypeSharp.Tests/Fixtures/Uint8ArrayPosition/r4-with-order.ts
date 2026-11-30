let t="";
function mark(tag: string, result: any): any {
    return {valueOf: () => { t += tag; return result; }};
}
function fail(tag: string, sent: any): any {
    return {valueOf: () => { t += tag; throw sent; }};
}
export function main(): any {
    const a = new Uint8Array([201,202,10,20,30,203,204]);
    const v = a.subarray(1,6).subarray(1,4);
    const sent: any = { code: 8 };
    let replaceCaught=false, indexCaught=false, range="",bigIndex="",bigValue="",invalidType="";
    try { v.with(mark("A",99),fail("B",sent)); } catch(e) { replaceCaught=e===sent; }
    try { v.with(fail("C",sent),mark("N",5)); } catch(e) { indexCaught=e===sent; }
    try { v.with(mark("D",99),mark("E",5)); } catch(e) { range=(e as any).name; }
    try { v.with(1n as any,mark("N",5)); } catch(e) { bigIndex=(e as any).name; }
    try { v.with(mark("F",1),1n as any); } catch(e) { bigValue=(e as any).name; }
    try { v.with(mark("G",99),1n as any); } catch(e) { invalidType=(e as any).name; }
    const replacement:any = { valueOf: () => { t += "I"; v[0]=55; return -257; }};
    const c = v.with(mark("H",-1),replacement);
    const snapshot = c.slice();
    v[0]=88;
    const sourceBeforeCopyMutation = v.slice();
    c[1]=77;
    const u: any = undefined;
    const c0 = v.with(mark("J",-1),u);
    return [replaceCaught,indexCaught,range,bigIndex,bigValue,invalidType,a,v,sourceBeforeCopyMutation,c,snapshot,c0,c===v,t];
}
