export function main(): any {
    class Date {
        static now(): number { return 11; }
        static parse(s: string): number { return 20 + s.length; }
        static UTC(y: number): number { return 30 + y; }
    }
    const parse = Date.parse;
    const utc = Date.UTC;
    return [Date.now(), Date.parse("AB"), parse("ABC"), utc(4)];
}
