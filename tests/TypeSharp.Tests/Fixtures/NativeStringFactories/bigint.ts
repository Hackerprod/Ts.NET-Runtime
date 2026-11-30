export function main():any {
 const n:any=1n;
 let a="", b="";
 try {String.fromCharCode(n);} catch(e) {const x:any=e; a=x.name;}
 try {String.fromCodePoint(n);} catch(e) {const x:any=e; b=x.name;}
 return [a,b];
}
