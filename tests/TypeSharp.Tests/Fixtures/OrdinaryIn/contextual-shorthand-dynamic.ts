export function main(): any {
    const from = 3;
    const type = undefined;
    const k = "from";
    const t = "type";
    return [k in {from}, t in {type}, t in {from}];
}
