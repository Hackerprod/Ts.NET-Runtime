export function main() {
    const d: any = new Date(0);
    d.parse = function (s: string) { return s; };
    return [d.parse("own"), Date.parse("1970-01-01"), d.getTime()];
}
