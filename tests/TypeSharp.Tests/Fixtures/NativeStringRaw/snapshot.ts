export function main(): any {
  const raw: any[] = ["first","E","F"];
  const template: any = {raw};
  const seg: any = {toString:()=>{ template.raw = ["wrong"]; return "A"; }};
  const sub: any = {toString:()=>{ raw.pop(); raw[1] = "B"; return "X"; }};
  raw[0] = seg;
  return String.raw(template,sub,"Y");
}
