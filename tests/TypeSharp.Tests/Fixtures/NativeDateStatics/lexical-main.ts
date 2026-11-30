function managed() {
    class Date {
        static now(v: number): number { return 10 + v; }
        static parse(v: number): number { return 20 + v; }
        static UTC(v: number): number { return 30 + v; }
    }
    const D = Date;
    const p = Date.parse;
    return [Date.now(1), p(2), D.UTC(3)];
}
function fields() {
    class Date {
        static now = 41;
        static parse = 42;
        static UTC = 43;
    }
    return [Date.now, Date.parse, Date.UTC];
}
function objectShadow() {
    const Date = { parse: function (v: number) { return v + 79; }};
    return Date.parse(1);
}
export function main() {
    const instance: any = new Date(0);
    const absent = typeof instance.parse;
    instance.parse = Date.parse;
    return [Date.parse("1970-01-01"), managed(), objectShadow(), absent, instance.parse("1970-01-02"), fields()];
}
