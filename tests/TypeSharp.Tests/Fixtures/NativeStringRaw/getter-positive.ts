let trace="";
class Parent {
  count:number; constructor(){this.count=2;}
  get length():any { trace+="G"+this.count; return {valueOf:()=>{trace+="N"; return this.count;}}; }
}
class Child extends Parent {}
export function main():any {
 const s:any=new Child(); s.count=2; s[0]=8; s[1]=9;
 const typed=new Child(); typed.count=2; const first:number=new Uint8Array(typed).length;
 const before=trace; trace="";
 const second:number=new Uint8Array(s).length;
 const root:any=String; const native=root.raw({raw:s},"X");
 return [first,before,second,native,trace];
}
