class Source {
  log: string;
  constructor() { this.log = ""; }
  get raw(): string[] { this.log += "R"; return ["A","B"]; }
}
export function main(): any {
  const t: any = new Source();
  try { return [String.raw(t, "X"), t.log]; }
  catch (e: any) { return [e.name,t.log]; }
}
