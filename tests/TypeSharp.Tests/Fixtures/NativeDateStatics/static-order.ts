export function main() {
    let trace = "";
    const token = {};
    let other: any;
    other = {toString: function () { trace += "S"; other.valueOf = function () { trace += "V"; return "1970"; }; return {}; }};
    const ignored: any = {toString: function () { trace += "T"; return "1999"; }, valueOf: function () { trace += "N"; return 1; }};
    function expr(letter: string, value: any): any { trace += letter; return value; }
    const p = Date.parse;
    const obj = {run: p};
    const parsed = obj.run(expr("E", other), expr("X", ignored), expr("Y", ignored));
    const second = p?.(...["1970-01-01"]);
    const masks: any = {toString: 2, valueOf: function () {trace += "M"; return "1970";}};
    const abort: any = {toString: function () { trace += "A"; throw token; }, valueOf: function () {trace += "!"; return "1970";}};
    let parsedAbrupt = false;
    try { p(abort); } catch (caught) { parsedAbrupt = caught === token; }
    const abortNum = {valueOf: function () { trace += "B"; throw token; }};
    let utcAbrupt = false;
    try { Date.UTC(NaN, abortNum, ignored); } catch (caught) { utcAbrupt = caught === token; }
    let bigInt = "";
    try { Date.UTC(1970n, ignored); } catch (caught) { const error: any = caught; bigInt = error.name; }
    const d: any = new Date(1234);
    d.toString = 8;
    const maskedDate = p(d);
    d.toString = function () { return "1970-01-02"; };
    const replacedDate = p(d);
    return [parsed, second, p(masks), parsedAbrupt, utcAbrupt, bigInt, maskedDate, replacedDate,
        p([new Date(-1)]), p(new Uint8Array([1, 2])), p === Date.parse, trace];
}
