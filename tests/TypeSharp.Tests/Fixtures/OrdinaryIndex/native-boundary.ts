export function main(): any {
  let log = "";
  const array: any = [13, 14];
  const str: any = "ab";
  const box: any = new String("ab");
  const date: any = new Date(0);
  const set: any = new Set([1, 2]);
  const re: any = /a/g;
  const bytes: any = new Uint8Array([5, 6]);
  const key: any = { toString: () => { log += "T"; return "lastIndex"; },
    valueOf: () => { log += "V"; return 1; } };
  const ordinary: any = {raw: 3, "TypeSharp.VM.Memory.TsObject": 9};
  const input: any = "raw";
  let arrayObj: any;
  try { arrayObj = array[key]; } catch (e) { arrayObj = "array error"; }
  return [arrayObj, array[1], str[1], box[1], date["getTime"] != null, set["size"],
    re[key], bytes[key], ordinary[input], ordinary[key], log];
}
