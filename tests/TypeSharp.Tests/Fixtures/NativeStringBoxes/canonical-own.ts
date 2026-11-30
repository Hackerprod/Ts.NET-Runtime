export function main():any {
 const other:any=new String("ORIGIN");
 const b:any=new String("42");
 const value=other.valueOf;
 const text=other.toString;
 b.valueOf=null;b.toString=value;
 const a=[b.charAt(0),String(b),new String(b).valueOf(),Number(b)];
 b.toString=undefined;b.valueOf=text;
 return [a,b.charAt(1),String(b),new String(b).valueOf(),Number(b)];
}
