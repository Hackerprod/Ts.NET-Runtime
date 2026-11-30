function tag(p: any, a: number, b: boolean): any { return [p[0], a, b]; }
export function main(): any { return tag`x${12 / 3}${/}/.test("}")}`; }
