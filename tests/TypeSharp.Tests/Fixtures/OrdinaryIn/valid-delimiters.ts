export function main(): any {
    const from = 1, type = undefined;
    const a = "from", b = "type", c = "return", d = "absent";
    return [a in {from,}, b in {from, type}, c in {return: 1, "next": 2,}, d in {}, a in { }];
}
