export function main():any {
  const nil:any = null;
  let trace="";
  const arg=()=>{ trace+="arg"; return 1; };
  let value:any;
  try { value=nil?.extra(arg()); } catch(e) { trace+="catch"; }
  return [trace,value];
}
