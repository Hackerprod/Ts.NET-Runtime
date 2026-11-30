let t = "";
function slot(a: Uint8Array, tag: string, result: number, mutate: boolean, stop: boolean, sent: any): any {
    return { valueOf: () => {
        t += tag;
        if (mutate) a[2] = 99;
        if (stop) throw sent;
        return result;
    } };
}
export function main(): any {
    const sent: any = { code: 5 };
    const caught: any[] = [];
    const result: any[] = [];
    for (let i=0;i<3;i++) {
        const a = new Uint8Array([10,20,30,40]);
        let caughtOne = false;
        try {
            a.fill(slot(a,"V",258,i===0,i===0,sent),slot(a,"S",0,i===1,i===1,sent),slot(a,"E",4,i===2,i===2,sent));
        } catch(e) { caughtOne = e===sent; }
        caught.push(caughtOne);
        result.push(a);
    }
    for (let i=0;i<3;i++) {
        const a = new Uint8Array([10,20,30,40]);
        let caughtOne = false;
        try {
            a.copyWithin(slot(a,"T",0,i===0,i===0,sent),slot(a,"S",1,i===1,i===1,sent),slot(a,"E",4,i===2,i===2,sent));
        } catch(e) { caughtOne = e===sent; }
        caught.push(caughtOne);
        result.push(a);
    }
    return [caught,result,t];
}
