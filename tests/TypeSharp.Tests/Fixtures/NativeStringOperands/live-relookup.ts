let t:string="";
class Parent {
 valueOf():any {t=t+"P";return 0;}
 toString():string {t=t+"S";return "A";}
}
class Child extends Parent {}
export function main():any {
 const x:any=new Child();
 const o:any={payload:1, valueOf:()=>{t=t+"O";return 1;},toString:()=>{t=t+"T";return "A";}};
 const mutation:any={toString:()=>{t=t+"M";x.valueOf=()=>{t=t+"N";return 1;};return "A";}};
 const fallback:any={};
 fallback.valueOf=()=>{t=t+"V";fallback.toString=()=>{t=t+"F";return "1";};return {};};
 return ["ZA".charAt(o), String(o), "ZA".includes(mutation,x), "ZA".charAt(fallback),t];
}
