let t:string="";
class Witness { toString():string {t=t+"S";return "A";} valueOf():number {t=t+"N";return 1;} }
class Child extends Witness {}
export function main():any {
  const s="ZA";
  const exact:any=new Witness(), child:any=new Child();
  const literal:any={};
  const fail:any={valueOf:()=>{t=t+"v";return {};},toString:()=>{t=t+"s";return {};}};
  const sentinel:any={which:17};
  const bad:any={valueOf:()=>{t=t+"B";throw sentinel;}};
  const arg:any={valueOf:()=>{t=t+"Q";return 65;}};
  const overridden:any=new Child();
  overridden.valueOf=undefined;
  overridden.toString=()=>{t=t+"O";return "1";};
  const defaults:any={valueOf:()=>{t=t+"D";return 1;}};
  const a:any[]=[];
  t="";a.push(s.charAt(overridden),String(overridden),t);
  t="";try {s.charCodeAt(fail);} catch(e:any){a.push(e.name,t);}
  t="";try {String(fail);} catch(e:any){a.push(e.name,t);}
  t="";try {String.fromCharCode(bad,arg);} catch(e:any){a.push(e===sentinel,t);}
  t="";a.push(String(defaults),s.charAt(defaults),t);
  t="";a.push(String(literal),String(exact),String(child),t);
  return a;
}
