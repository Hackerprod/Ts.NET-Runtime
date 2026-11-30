type String = string;
type Alias = String;
export function main():any { const p: Alias="primitive"; const b=new String("Q"); const v:string=b.toString(); return [p,typeof b,v,b.length]; }
