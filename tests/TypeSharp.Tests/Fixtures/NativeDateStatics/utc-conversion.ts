export function main() {
    let trace = "";
    const year = { valueOf: function() { trace += "Y"; return "1970"; } };
    const month = { valueOf: function() { trace += "M"; return ""; } };
    const day = { valueOf: function() { trace += "D"; return {}; }, toString: function() { trace += "d"; return "1"; } };
    const tail = { valueOf: function() { trace += "X"; return 9; } };
    const u: any = Date.UTC;
    const a = u(year, month, day, null, false, [0], [12], tail);
    const invalid = u(Infinity, month);
    let error = "";
    try { u(NaN, { valueOf: function() { trace += "E"; throw "stop"; } }, day); } catch (e) { error = e as string; }
    let bigintError = "";
    try { u(1970n, month); } catch (e) { bigintError = (e as any).name; }
    return [a, invalid, error, bigintError, trace];
}
