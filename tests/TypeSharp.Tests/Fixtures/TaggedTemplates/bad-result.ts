function tag(p: string[], n: number): string { return p[0] + n; }
export function main(): number { return tag`value:${7}`; }
