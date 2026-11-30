export function main(): any {
  let trace = "";
  const sentinel: any = {id:77};
  const segment: any = {toString:()=>{trace += "S";return "A";}};
  const extra = (): any => {trace += "E";throw sentinel;};
  try { String.raw({raw:[segment]},extra()); }
  catch (e: any) { return [e === sentinel, trace]; }
  return [];
}
