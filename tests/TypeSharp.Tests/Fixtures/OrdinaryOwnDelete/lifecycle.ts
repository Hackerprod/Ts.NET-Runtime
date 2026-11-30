export function makeReceiver(): any { return { slot: 3, "5": 5, keep: 2 }; }
export function makeKey(): any {
    const own: any = { count: 0, fail: false, toString: function () {
        this.count += 1;
        if (this.fail) throw "hook";
        return "slot";
    }};
    return own;
}
export function makeNumericKey(): any {
    const own: any = { count: 0, toString: function () {
        this.count += 1;
        return 5;
    }};
    return own;
}
export function remove(receiver: any, key: any): boolean { return delete receiver[key]; }
export function removeNamed(receiver: any): boolean { return delete receiver.slot; }
export function main(): any {
    const receiver = makeReceiver();
    const key = makeKey();
    return [remove(receiver, key), "slot" in receiver, receiver.keep, key.count];
}
