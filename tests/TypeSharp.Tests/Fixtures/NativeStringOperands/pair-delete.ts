export function main():any {
 let trace="";
 const replacement:any={toString:()=>{trace=trace+"R";return "X";}};
 const needle:any={toString:()=>{trace=trace+"N";delete replacement.toString;return "A";}};
 const first="ZA".replace(needle,replacement);
 const separator:any={toString:()=>{trace=trace+"S";return "A";}};
 const limit:any={valueOf:()=>{trace=trace+"L";delete separator.toString;return 9;}};
 const second="ZA[object Object]B".split(separator,limit);
 return [first,second,trace];
}
