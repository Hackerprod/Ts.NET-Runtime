let log = "";
const o:any = {x: undefined, y: 2, z: 3};
function r():any { log += "r"; return o; }
function k():any { log += "k"; return {toString: () => {log += "c"; return "y";}}; }
export function main() {
  const audit = "x" in o;
  const a = delete (r().x);
  const b = delete ((r()[k()]));
  const c = delete (r()[k()] as any);
  const d = delete r()?.z;
  const e = delete r()?.z;
  return [[audit,a,b,c,d,e], ["x" in o, "y" in o, "z" in o], log];
}
