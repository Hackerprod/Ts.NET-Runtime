function tag(p: any) { return [p[0], p.raw[0]]; }
export function main() { return tag`xy
z\
w`; }
