
export function main():any { let trace=""; const x:any={toString:()=>{trace+="s";return "Z";},valueOf:()=>{trace+="v";return 3;}}; const y:any={toString:()=>{trace+="T";return {};},valueOf:()=>{trace+="V";return 2;}}; const a:any=new String(x, (trace+="a")); const b:any=new String(y); return [trace,a[0],b[0]]; }
