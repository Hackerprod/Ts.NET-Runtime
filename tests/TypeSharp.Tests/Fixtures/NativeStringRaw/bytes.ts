export function main(): any {
  const a = new Uint8Array([4,5]);
  const hook: any = {toString:()=>{a[1]=9; return "X";}};
  return [String.raw({raw:a}, hook), String.raw({raw:new Uint8Array(0)}), String.raw({raw:["L","R"]},a)];
}
