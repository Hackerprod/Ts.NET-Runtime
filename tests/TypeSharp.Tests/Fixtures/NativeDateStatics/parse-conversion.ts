export function main() {
    const p: any = Date.parse;
    let trace = "";
    const a = { toString: function() { trace += "S"; return "1970-01-01T00:00:00.012Z"; }, valueOf: function() { trace += "V"; return 1; } };
    const b = { toString: function() { trace += "O"; return {}; }, valueOf: function() { trace += "v"; return "1970-01-01T00:00:00.034Z"; } };
    let abrupt = "";
    try { p({ toString: function() { trace += "E"; throw "stop"; }, valueOf: function() { trace += "X"; return 0; } }); } catch (e) { abrupt = e as string; }
    const d: any = new Date(22);
    d.toString = function () { trace += "d"; return "1970-01-01T00:00:00.056Z"; };
    const dn = p(d);
    return [p(a), p(b), p(["1970-01-01T00:00:00.078Z"]), p(undefined), p(null), dn, abrupt, trace];
}
