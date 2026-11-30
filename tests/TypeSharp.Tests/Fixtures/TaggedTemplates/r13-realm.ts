let issued: any;
class Hold {
  label = "instance";
  saved: any;
  managed(p: any) { return [this.label, p[0]]; }
  get tag(): any {
    if (this.saved) return this.saved;
    issued = this.managed;
    return issued;
  }
}
export function make() { return new Hold(); }
export function read() { return issued; }
function invoke(o: Hold) { return o.tag`x`; }
export function main() { return invoke(new Hold()); }
export function run(o: Hold) {
  try { return invoke(o); } catch (e) { return (e as any).name; }
}
