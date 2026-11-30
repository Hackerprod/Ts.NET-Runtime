let t:string="";
function numberArg(name:string,n:number):any {
 t=t+name;
 return {valueOf:()=>{t=t+name.toUpperCase();return n;}};
}
function textArg(name:string,s:string):any {
 t=t+name;
 return {toString:()=>{t=t+name.toUpperCase();return s;}};
}
export function main():any {
 const out:any[]=[];
 t=""; out.push("ZA".includes(textArg("a","A"),numberArg("b",1)),t);
 t=""; out.push("ZA".split(textArg("c","A"),numberArg("d",0)).length,t);
 t=""; out.push("ZA".replace(textArg("e","Q"),textArg("f","R")),t);
 t=""; out.push("ZA".padEnd(numberArg("g",2),textArg("h","X")),t);
 t=""; out.push((String as any)(textArg("i","I"),textArg("j","J")),t);
 t=""; out.push(String.fromCharCode(numberArg("k",65),numberArg("l",66)),t);
 t=""; try { String.fromCodePoint(numberArg("m",65),numberArg("n",-1),numberArg("o",66)); } catch(e:any) {out.push(e.name,t);}
 return out;
}
