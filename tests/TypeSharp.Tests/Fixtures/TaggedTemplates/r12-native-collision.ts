let calls = "";
class String {
  label = "managed";
  charAt(p: any) { calls += "M"; return [this.label, p[0], calls]; }
  get tag(): any { calls += "G"; return this.charAt; }
}
function make() { return new String(); }
function charKey() { return "charAt"; }
function tagKey() { return "tag"; }
export function main() {
  calls = "";
  const dot = make()[charKey()]`a`;
  const getter = make()[tagKey()]`b`;
  return [dot, getter];
}
