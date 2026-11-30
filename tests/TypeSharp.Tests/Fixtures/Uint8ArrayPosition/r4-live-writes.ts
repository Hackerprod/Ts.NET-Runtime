let t="";
function mark(tag: string, result: any): any {
    return {valueOf: () => { t += tag; return result; }};
}
export function main(): any {
    const a = new Uint8Array([201,202,10,20,30,40,50,203,204]);
    const view = a.subarray(1,8).subarray(1,6);
    const target:any = { valueOf: () => { t += "A"; view[2]=77; return 1.9; } };
    const first = view.copyWithin(target,mark("B",-100),mark("C",-1));
    const middle = view.slice();
    const source:any = { valueOf: () => { t += "D"; view[3]=88; return -3.8; } };
    const second = view.copyWithin(mark("E",-Infinity),source,mark("F",Infinity));
    const copied = view.slice();
    const noCopy = view.copyWithin(mark("G",99),mark("H",0),mark("I",4));
    const noFill = view.fill(mark("J",258),mark("K",4),mark("L",2));
    const e = new Uint8Array(0);
    const emptyFill = e.fill(mark("M",258),mark("N",0),mark("O",0));
    const emptyCopy = e.copyWithin(mark("P",0),mark("Q",0),mark("R",0));
    const beforeFill = view.slice();
    const same = view.fill(mark("S",-257.8),mark("T",-2.9),undefined);
    const defaultStart = new Uint8Array([1,2,3]).fill(mark("U",256),undefined,mark("V",2));
    const u: any = undefined;
    const omitted = new Uint8Array([1,2,3]).fill(u);
    const copyOmitted = new Uint8Array([1,2,3]).copyWithin(mark("W",0),mark("X",1));
    return [a,view,middle,copied,beforeFill,defaultStart,omitted,copyOmitted,e,
        first===view,second===view,noCopy===view,noFill===view,emptyFill===e,emptyCopy===e,same===view,t];
}
