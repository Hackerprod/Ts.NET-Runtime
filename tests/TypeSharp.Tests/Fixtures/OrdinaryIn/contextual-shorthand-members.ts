export function main(): any {
    const as = 1; const of = 2; const get = 3; const set = 4;
    const abstract = 5; const number = 6; const string = 7;
    const a = "as"; const o = "of"; const g = "get"; const s = "set";
    const ab = "abstract"; const n = "number"; const st = "string";
    return [a in {as}, o in {of}, g in {get}, s in {set}, ab in {abstract}, n in {number}, st in {string}];
}
