export function main():any {
 const S:any=String; const key:string="fromCodePoint";
 const f:any=S.fromCharCode; const g:any=S[key];
 return [typeof S,typeof f,typeof g,f===S.fromCharCode,f===g];
}
