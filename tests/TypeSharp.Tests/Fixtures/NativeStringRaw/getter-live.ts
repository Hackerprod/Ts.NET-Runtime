class Source {
  saved: number;
  log: string;
  constructor() { this.saved = 2; this.log = ""; }
  get length(): number {
    const x: any = this;
    this.log += "G";
    x["1"] = "Z";
    return this.saved;
  }
}
export function main(): any {
  const o: any = new Source();
  o["0"] = "A"; o["1"] = "B";
  const a = String.raw({raw:o},"X");
  const data: any = {0:"Q",length:undefined};
  return [a,o.log,String.raw({raw:data},"X")];
}
