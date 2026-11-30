export function main(): any {
    const from = 3;
    const type = undefined;
    return ["from" in {from}, "type" in {type}, ({from}).from];
}
