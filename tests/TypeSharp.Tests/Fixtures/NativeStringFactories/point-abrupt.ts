let trace:string="";
class Input {
 n:number;
 constructor(n:number){this.n=n;}
 valueOf():number {trace=trace+String(this.n);if(this.n===2)throw "chosen";return this.n;}
}
export function main():any {
 const a:any=new Input(1), b:any=new Input(2), c:any=new Input(3);
 let cc:any="", cp:any="";
 try {String.fromCharCode(a,b,c);} catch(e) {cc=e;}
 const first=trace;
 trace="";
 try {String.fromCodePoint(a,b,c);} catch(e) {cp=e;}
 return [cc,first,cp,trace];
}
