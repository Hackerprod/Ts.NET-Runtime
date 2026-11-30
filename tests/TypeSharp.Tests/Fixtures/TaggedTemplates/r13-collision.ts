let calls = "";
class String {
  label = "managed";
  charAt(p: any, n: number = 7, ...extra: number[]) {
    calls += "M"; return [this.label, p[0], n, extra.length, calls];
  }
  get tag(): any { calls += "G"; return this.charAt; }
}
function make(): String { return new String(); }
function via(o: String) { return o.tag`b${9}${4}`; }
export function main() {
  calls = "";
  const receiver = make();
  const direct = receiver.charAt`a`;
  let getter: any;
  try { getter = via(receiver); } catch (e) { getter = (e as any).name; }
  let ordinary: any;
  try { ordinary = receiver.charAt(["c"], 2); } catch (e) { ordinary = (e as any).name; }
  let detached: any;
  try { const held: any = receiver.charAt; detached = held`d`; } catch (e) { detached = (e as any).name; }
  return [direct, getter, ordinary, detached, calls];
}
