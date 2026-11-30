function tag(p: any, x: any, y: any) { return [p[0], p[1], p[2], x, y]; }
export function main() { return tag`before${"}"}between${`nested${4}`}after`; }
