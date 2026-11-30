function tag(p: string[], n: number): string { return p[0] + n; }
export function main(): string { return tag`value:${"bad"}`; }
