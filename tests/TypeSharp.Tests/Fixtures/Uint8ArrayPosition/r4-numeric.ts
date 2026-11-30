export function main(): any {
    const a = new Uint8Array([7,9,7]);
    const d:any = a;
    const u:any = undefined;
    const f = new Uint8Array([1,2,3]);
    const c = new Uint8Array([1,2,3]);
    const ws = new Uint8Array([1,2,3]);
    const copy = ws.with(-1,258);
    const fill = f.fill(258,undefined,undefined);
    const within = c.copyWithin(0,1,undefined);
    return [a.at(-1),a.at(99),a.includes(9,2),a.indexOf(7,1),
        d.lastIndexOf(7),d.lastIndexOf(7,undefined),d.lastIndexOf(7,u),
        f,c,ws,copy,fill===f,within===c,copy===ws];
}
