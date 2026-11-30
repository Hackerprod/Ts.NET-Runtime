export function rawMain(): any {
    let a: any = {slot: 2, "TypeSharp.VM.Memory.TsObject": 8};
    let key: any = {toString: () => "slot"};
    a[key] += 1;
    return [a["slot"], a["TypeSharp.VM.Memory.TsObject"]];
}
