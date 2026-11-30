type Box = String;
type Primitive = string;
export function main(): any { const b: Box = new String("Q"); const p: Primitive="P"; const v:string=b.valueOf(); const c:string=b.charAt(0); return [typeof b,b.length,v,c,p]; }
