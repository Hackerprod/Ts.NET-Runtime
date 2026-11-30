export function makeReceiver(): any {
    return {slot: 3, "TypeSharp.VM.Memory.TsObject": 11};
}
export function makeKey(): any {
    let key: any = {};
    key = {count: 0, fail: false, toString: () => {
        key.count += 1;
        if (key.fail) throw "hook";
        return "slot";
    }};
    return key;
}
export function read(receiver: any, key: any): any { return receiver?.[key]; }
export function store(receiver: any, key: any, value: any): any { return receiver[key] = value; }
export function main(): any { return read(makeReceiver(), makeKey()); }
export function makeNumericKey(): any {
    let key: any = {};
    key = {count: 0, toString: () => {
        key.count += 1;
        return 5;
    }};
    return key;
}
