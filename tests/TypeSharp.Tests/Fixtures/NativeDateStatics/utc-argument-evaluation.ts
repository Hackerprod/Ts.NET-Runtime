export function main() {
    let trace = "";
    function make(label: string, number: number) {
        trace += label;
        return { valueOf: function () { trace += label.toUpperCase(); return number; } };
    }
    const u: any = Date.UTC;
    const value = u(make("y", 1970), make("m", 0), 1, 0, 0, 0, 12, make("x", 5));
    return [value, trace];
}
