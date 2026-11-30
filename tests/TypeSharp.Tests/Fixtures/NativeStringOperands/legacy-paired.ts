export function main():any {
 let trace="";
 const late:any={};
 const first:any={toString:()=>{trace=trace+"N";late.toString=()=>"X";return "A";}};
 const replaced="A".replaceAll(first,late);
 const limit:any={valueOf:()=>{trace=trace+"L";return 0;}};
 const split="A[object Object]A".split({},limit);
 const regex="ZA".replace(/A/,{toString:()=>{trace=trace+"R";return "X";}} as any);
 return [replaced,split,regex,trace];
}
