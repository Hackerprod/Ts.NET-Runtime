export function main() {
    const p: any = Date.parse;
    return [p(new Date(1234)), p(new Date(-1)), p(new Date(0)), p(new Date(NaN))];
}
