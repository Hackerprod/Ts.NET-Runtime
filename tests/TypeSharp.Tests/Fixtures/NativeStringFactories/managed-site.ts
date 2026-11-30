class Ordinary {
  fromCharCode(n: number) { return n + 7; }
  fromCodePoint(n: number) { return n + 8; }
}
function charSite(receiver: any) { return receiver.fromCharCode(65); }
function pointSite(receiver: any) { return receiver.fromCodePoint(66); }
export function main() {
  const ordinary: any = new Ordinary();
  const root: any = String;
  return [charSite(ordinary),charSite(ordinary),charSite(root),charSite(ordinary),
    pointSite(ordinary),pointSite(ordinary),pointSite(root),pointSite(ordinary)];
}
