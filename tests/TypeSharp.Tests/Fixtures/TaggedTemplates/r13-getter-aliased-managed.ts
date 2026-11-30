let trace = "";
class Box { label = "box"; method(p: any, n: number) { trace += "T"; return [this.label, p[0], n, trace]; } get tag(): any { trace += "G"; return this.method; } }
function sub() { trace += "S"; return 9; }
function run(obj: Box) { return obj.tag`x${sub()}`; }
export function main() { trace = ""; return [run(new Box()), trace]; }
