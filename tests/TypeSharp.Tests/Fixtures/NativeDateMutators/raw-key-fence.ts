export function main(): any {
  const date: any = new Date(5);
  const key: any = 1;
  const donor: any = new Date(99);
  date[1] = donor.setTime;
  let result: any;
  let error: any;
  try { result = date[key](7); } catch (e) { error = (e as any).name; }
  return [result,error,date.getTime(),donor.getTime()];
}
