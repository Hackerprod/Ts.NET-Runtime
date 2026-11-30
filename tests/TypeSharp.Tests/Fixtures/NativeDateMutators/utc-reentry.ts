export function main() {
  const changes: any[] = [];
  const methods: string[] = ["setUTCFullYear","setUTCMonth","setUTCDate","setUTCHours","setUTCMinutes","setUTCSeconds","setUTCMilliseconds"];
  for (const key of methods) {
    const d: any = new Date("2000-02-02T13:14:15.016Z");
    const change = { valueOf: function () { d.setTime(981173106007); return 1; } };
    const t = d[key](change);
    const row: any[] = [key, t, d.toISOString()];
    changes.push(row);
  }
  return changes;
}
