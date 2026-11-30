export function main(): any {
  const raw: any = new String("😀");
  const template: any = new String("ignored");
  template.raw = raw;
  const s = String.raw(template,"Z");
  return [s.length,s.charCodeAt(0),s.charCodeAt(1),s.charCodeAt(2)];
}
