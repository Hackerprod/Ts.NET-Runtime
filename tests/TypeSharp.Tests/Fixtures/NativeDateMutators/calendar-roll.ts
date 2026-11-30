export function main() {
  const d: any = new Date(-1);
  const rows: any[] = [];
  let res = d.setUTCFullYear(-400, 1, 29);
  rows.push([res,d.toISOString()]);
  res = d.setUTCMonth(-13, 0);
  rows.push([res,d.toISOString()]);
  res = d.setUTCHours(-1.75, 120.5, -61.8, 1001.9);
  rows.push([res,d.toISOString()]);
  res = d.setTime(-0.9);
  rows.push([res,d.getTime()]);
  res = d.setTime(-8640000000000000);
  rows.push([res,d.toISOString(),d.setUTCMilliseconds(-1)]);
  res = d.setTime(8640000000000000);
  rows.push([res,d.toISOString(),d.setUTCDate(14)]);
  rows.push([d.setUTCHours(1,undefined),d.getTime(),d.setTime()]);
  const huge: any = new Date(123);
  rows.push([huge.setUTCHours(1e15,-6e16,0,7),huge.getTime()]);
  const wider: any = new Date(123);
  rows.push([wider.setUTCHours(1e20,-6e21,0,7),wider.getTime()]);
  return rows;
}
