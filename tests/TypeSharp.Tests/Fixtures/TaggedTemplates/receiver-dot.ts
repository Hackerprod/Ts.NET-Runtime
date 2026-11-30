let seen = "";
class Owner {
  label = "this";
  tag(p: any, a: any, b: any) { seen += "T"; return [this.label, p.raw[1], a, b, seen]; }
}
function owner() { seen += "R"; return new Owner(); }
function key() { seen += "K"; return "tag"; }
function a() { seen += "A"; return 4; }
function b() { seen += "B"; return 6; }
export function main() { return owner().tag`x${a()}\n${b()}z`; }
