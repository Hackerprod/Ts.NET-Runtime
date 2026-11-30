export function main() {
  const root: any = String;
  const c = String.fromCharCode;
  const p = String.fromCodePoint;
  const key: string = "fromCodePoint";
  const erased: any = root[key];
  const borrowed: any = {fromCharCode: c};
  const other: any = {fromCharCode: (n: number) => n + 1};
  function atSite(x: any) { return x.fromCharCode(65); }
  function shadow(String: any) { return String.fromCharCode(75); }
  const literal: any = "text";
  const a = [66], b = [68];
  return [c === String.fromCharCode, (c as any) === p, erased === p, c(...a), p(...b),
    root["fromCharCode"](65), atSite(other), atSite(root), atSite(borrowed), atSite(other),
    shadow(other), typeof literal.fromCharCode, typeof literal.fromCodePoint,
    String.fromCharCode(65, ...a, 67, ...b, 69),
    String.fromCodePoint(65, ...a, 67, ...b, 69),
    String.fromCharCode(...([] as number[])), String.fromCodePoint(...([] as number[]))];
}
