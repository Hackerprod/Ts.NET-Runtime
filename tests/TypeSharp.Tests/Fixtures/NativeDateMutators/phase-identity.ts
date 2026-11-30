export function main() {
  const d: any = new Date(1000);
  let log = "";
  const token = {x: 1};
  function evaluate() {
    log += "E";
    d.setTime(1001);
    return {valueOf:function(){log += "A"; d.setTime(1002); return 2;}};
  }
  const r = d.setUTCSeconds(evaluate());
  let exact = false;
  try { d.setUTCMinutes({valueOf:function(){log += "B"; d.setTime(77); throw token;}},{valueOf:function(){log += "C";return 1;}}); } catch(e) { exact = e === token; }
  return [r,d.getTime(),log,exact];
}
