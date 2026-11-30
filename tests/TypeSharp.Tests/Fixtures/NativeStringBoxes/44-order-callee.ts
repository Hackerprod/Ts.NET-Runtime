
export function main():any { let t=""; const b:any=new String("Q"); const r=()=>{t+="R";return b;}; const k=()=>{t+="K";return "charAt";}; const p=()=>{t+="P";b.charAt=()=>"next";return [0];}; return [r()[k()](...p()), b.charAt(0), t]; }
