function own(p: any, n: any) { return [this?.label, p[0], n]; }
const x: any = { label: "hello", own };
export function main() { return x["own"](["u"], 5); }
