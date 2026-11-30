export function makeKey(): any {
    return {
        count: 0,
        fail: false,
        toString: function(): any {
            this.count = this.count + 1;
            if (this.fail) throw "hook";
            return "slot";
        }
    };
}
export function makeNumericKey(): any {
    return { toString: () => 123456789n };
}
export function query(key: any): boolean {
    return key in {slot: undefined, "123456789": true, "0": true, "-9223372036854775808": true,
        "18446744073709551615": true, "12.125": true, "N": true};
}
export function main(): any { return query(makeKey()); }
