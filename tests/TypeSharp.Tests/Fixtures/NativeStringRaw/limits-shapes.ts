export function main(): any {
  const sentinel: any = {identity: 12};
  let log = "";
  const abrupt: any = { toString: () => { log += "T"; throw sentinel; } };
  const huge: any = {0:abrupt,length:Infinity};
  const bad: any = {valueOf:()=>({}),toString:()=>({})};
  const fallback: any = {valueOf:()=>{log+="V"; return {};},
    toString:()=>{log+="S"; return 1;}};
  let a = false, b = "", c = "";
  try { String.raw({raw:huge}); } catch(e: any) { a = e === sentinel; }
  try { String.raw({raw:{length:1n}}); } catch(e: any) { b = e.name; }
  try { String.raw({raw:{length:bad}}); } catch(e: any) { c = e.name; }
  return [a,b,c,String.raw({raw:{0:"Y",length:fallback}}),log,
    String.raw({raw:{length:NaN}}), String.raw({raw:{length:-Infinity}}),
    String.raw({raw:true}), String.raw({raw:new Map()}), String.raw({raw:new Set()})];
}
