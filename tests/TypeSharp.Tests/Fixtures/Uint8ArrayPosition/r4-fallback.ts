let t="";
export function main(): any {
    const a = new Uint8Array([7,9]);
    const fallback: any = {
        valueOf: () => { t += "A"; return {}; },
        toString: () => { t += "B"; return "-1"; }
    };
    const fast: any = {
        valueOf: () => { t += "C"; return undefined; },
        toString: () => { t += "N"; throw "unreachable"; }
    };
    let reRead:any;
    reRead = {
        valueOf: () => { t += "D"; reRead.toString = () => { t += "E"; return "-1"; }; return {}; },
        toString: () => { t += "N"; return "0"; }
    };
    const absent: any = { valueOf: () => { t += "F"; return {}; } };
    const shadow: any = { valueOf: () => { t += "G"; return {}; }, toString: undefined };
    const dual: any = {
        valueOf: () => { t += "H"; return {}; },
        toString: () => { t += "I"; return {}; }
    };
    const skip: any = { valueOf: 3, toString: () => { t += "J"; return "-1"; } };
    const good:any[] = [a.at(fallback),a.at(fast),a.at(reRead),a.at(absent)];
    let s="",d="";
    try { a.at(shadow); } catch(e) { s=(e as any).name; }
    try { a.at(dual); } catch(e) { d=(e as any).name; }
    const x=a.at(skip);
    return [good,s,d,x,t];
}
