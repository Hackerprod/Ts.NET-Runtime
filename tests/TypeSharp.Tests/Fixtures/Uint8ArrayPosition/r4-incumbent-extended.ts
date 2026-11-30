let t="";
function mark(tag: string, result: any): any {
    return {valueOf: () => { t += tag; return result; }};
}
export function main(): any {
    const a=new Uint8Array([101,10,20,30,40,102]);
    const s=a.slice(mark("A",1),mark("B",4));
    const v=a.subarray(mark("C",1),mark("D",4));
    const before=v.toReversed();
    const elt:any=mark("F",258);
    const ret=v.set([elt],mark("E",1));
    let err="";
    try { v.set([mark("N",7)],mark("G",3)); } catch(e) { err=(e as any).name; }
    const inPlace=v.reverse();
    s[0]=71; before[0]=72;
    return [a,s,v,before,ret,err,inPlace===v,before===v,t];
}
