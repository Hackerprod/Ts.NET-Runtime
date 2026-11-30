
export function main():any { const b:any=new String("Q"); b.note=3; b["01"]="x"; b[2]="z"; const lookup=(n:string):string=>n; return [b.note,b[lookup("01")],b[2],b[0],b.length]; }
