export function main() {
  const keys = ["setUTCFullYear","setUTCMonth","setUTCDate","setUTCHours","setUTCMinutes","setUTCSeconds","setUTCMilliseconds","setTime"];
  const rows: any[] = [];
  for (const key of keys) {
    const v: any = new Date(0);
    const x: any = new Date(NaN);
    const y: any = new Date(0);
    const r1 = v[key]({valueOf:function(){v.setTime(NaN);return 2;}});
    const r2 = x[key]({valueOf:function(){x.setTime(981173106007);return 2;}});
    let thrown = "";
    try { y[key]({valueOf:function(){y.setTime(777);throw "ordinary marker";}}); } catch (e) { thrown = e as string; }
    const row: any[] = [key,r1,v.getTime(),r2,x.getTime(),thrown,y.getTime()];
    rows.push(row);
  }
  return rows;
}
