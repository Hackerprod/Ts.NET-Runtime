export function main(): any {
 const short = undefined;
 const a = "short"; const b = "type"; const c = "abc"; const d = "ABC";
 return [a in { short }, b in {type: 1}, c in {"a\u0062c": 2}, d in {"a\u0062c": 2}, ({7: 9})[7]];
}
