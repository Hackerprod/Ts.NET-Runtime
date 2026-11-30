let t = "";
function key(mark: string): any {
    return { toString: () => { t += mark; return "slot"; } };
}
export function main() {
    t = "";
    const obj: any = { slot: 7 };
    const { [key("D")]: a } = obj;
    const { [key("R")]: b, ...rest } = obj;
    let c: any = 0;
    ({ [key("A")]: c } = obj);
    [obj[key("W")]] = [8];
    const literal: any = { [key("N")]: 9 };
    return [a, b, c, obj.slot, rest.slot, literal.slot, t];
}
