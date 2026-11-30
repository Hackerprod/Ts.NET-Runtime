export function main() {
    let trace = "";
    function make() {
        trace += "E";
        return { valueOf: function () { trace += "V"; return 0; },
            toString: function () { trace += "S"; return "0"; } };
    }
    const n: any = Date.now;
    const value = n(make());
    return [typeof value, trace, Math.floor(value) === value];
}
