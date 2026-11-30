let t:string="";
class Operand {toString():string {t=t+"S";return "x";}}
export function main():any {
  const x:any=new Operand();
  const S=String;
  const A:any=S;
  const xs:any[]=[x];
  const o:any={S:S};
  const local:any=(v:any)=>"shadow";
  function apply(String:any,v:any):any { return String(v); }
  return [String(x),S(x),A(x),o.S(x),S(...xs),apply(S,x),apply(local,x),typeof S,S===String, t];
}
