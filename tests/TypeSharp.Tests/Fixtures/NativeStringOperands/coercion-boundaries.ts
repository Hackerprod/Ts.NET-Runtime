let trace:string="";
class Parent {
 valueOf():number {trace=trace+"N"; return 1;}
 toString():string {trace=trace+"S"; return "x";}
}
class Child extends Parent {}
export function main():any {
 trace="";
 const x:any=new Child(), own:any={valueOf:()=>{trace=trace+"P";return 1;}};
 const s="Z😀";
 return [String(x),s.charAt(x).length,s.charCodeAt(x),s.codePointAt(x),s.charCodeAt(own),trace];
}
