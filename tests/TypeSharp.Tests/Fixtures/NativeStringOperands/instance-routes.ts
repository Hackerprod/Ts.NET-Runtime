let t:string="";
class Parent {valueOf():number { t=t+"N";return 1;}}
class Child extends Parent {}
export function main():any {
 const typed="ZA";
 const erased:any=typed;
 const own:any={valueOf:()=>{t=t+"O";return 1;}};
 const child:any=new Child();
 const key:string="charCodeAt";
 const lookalike:any={charCodeAt:(_x:any)=>777};
 const args:any[]=[own];
 function atSite(r:any,x:any):any {return r.charCodeAt(x);}
 const out:any[]=[];
 try {out.push(typed.charCodeAt(own));} catch(e:any){out.push(e.name);}
 try {out.push(erased.charCodeAt(child));} catch(e:any){out.push(e.name);}
 try {out.push(typed["charCodeAt"](own));} catch(e:any){out.push(e.name);}
 try {out.push(erased[key](child));} catch(e:any){out.push(e.name);}
 try {out.push(typed.charCodeAt(...args));} catch(e:any){out.push(e.name);}
 try {out.push(atSite(lookalike,own));} catch(e:any){out.push(e.name);}
 try {out.push(atSite(erased,own));} catch(e:any){out.push(e.name);}
 try {out.push(atSite(lookalike,child));} catch(e:any){out.push(e.name);}
 out.push(t);
 return out;
}
