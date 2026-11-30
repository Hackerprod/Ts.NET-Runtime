let t = "";
function hook(tag: string, value: any): any {
    return { valueOf: () => { t += tag; return value; } };
}
function fail(tag: string, sent: any): any {
    return { valueOf: () => { t += tag; throw sent; } };
}
export function main(): any {
    const a = new Uint8Array([7,9,7]);
    const d: any = a;
    const empty = new Uint8Array(0);
    const sent: any = { code: 5 };
    const needle: any = fail("N",sent);
    const nonempty: any[] = [
        a.includes(needle,hook("A",0)), a.indexOf(needle,hook("B",0)), a.lastIndexOf(needle,hook("C",0))
    ];
    const never = fail("Q",sent);
    const missed: any[] = [empty.includes(7,never),empty.indexOf(7,never),empty.lastIndexOf(7,never)];
    let caught = false;
    try { empty.at(fail("D",sent)); } catch (e) { caught = e === sent; }
    const benign = empty.at(hook("E",0));
    const u: any = undefined;
    const boundaries: any[] = [
        a.at(hook("F",-1.9)), a.at(hook("G","no number")), a.at(hook("H",-4)),
        a.at(hook("I",Infinity)), a.at(hook("J",-Infinity)), a.at(u),
        d.lastIndexOf(7),d.lastIndexOf(7,undefined),d.lastIndexOf(7,u),
        a.indexOf(7,hook("K",-50)),a.indexOf(7,hook("L",Infinity)),a.indexOf(7,hook("M",-Infinity)),
        a.lastIndexOf(7,hook("O",Infinity)),a.lastIndexOf(7,hook("P",-Infinity)),
        a.lastIndexOf(7,hook("R",-50)),a.lastIndexOf(7,hook("S",-2.1)),
        a.includes("7" as any),a.includes(true as any),a.includes(7n as any),
        a.indexOf("7" as any),a.indexOf(true as any),a.indexOf(7n as any),
        a.lastIndexOf("7" as any),a.lastIndexOf(true as any),a.lastIndexOf(7n as any)
    ];
    const mut: any = { valueOf: () => { t += "T"; a[1]=25; return 1; } };
    const live = a.indexOf(25,mut);
    const atMut: any = { valueOf: () => { t += "U"; a[0]=42; return 0; } };
    const atLive = a.at(atMut);
    return [nonempty,missed,caught,benign,boundaries,live,atLive,a,t];
}
