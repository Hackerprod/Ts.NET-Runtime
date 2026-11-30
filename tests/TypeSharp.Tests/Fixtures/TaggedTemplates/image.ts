function tag(p: any): any { return p; }
export function main(): any { return tag`🙂\uD800${1}\uDC00`; }
export function other(): any { return tag`🙂\uD800${1}\uDC00`; }
export function two(): any { return [tag`same`, tag`same`]; }
