import { makeOldBuiltin } from "./old-builtin.ts";
import { makeOldLexical, oldLexicalMain } from "./old-lexical.ts";
export function consumerMain(): any {
  const oldBuiltin: any = makeOldBuiltin();
  const oldLexical: any = makeOldLexical();
  const donor: any = new Date(1);
  const positive: any = new Date(2);
  const intrinsic = donor.setTime;
  let coercions = 0;
  let errors = "";
  const input = { valueOf: function () { coercions += 1; return 8; } };
  oldBuiltin.keep = intrinsic;
  oldLexical.keep = intrinsic;
  positive.keep = intrinsic;
  try { oldBuiltin.keep(input); } catch (err) { errors += (err as any).name; }
  try { oldLexical["keep"](input); } catch (err) { errors += (err as any).name; }
  const success = positive["keep"](input);
  const copy1 = new Date(oldBuiltin);
  const copy2 = new Date(oldLexical);
  const before = [copy1.getTime(),copy2.getTime()];
  const setters = [typeof oldBuiltin.setTime,typeof oldLexical.setTime,typeof positive.setTime,typeof copy1.setTime];
  return [setters,errors,coercions,success,positive.getTime(),donor.getTime(),before,
    copy1.setTime(21),copy2.setTime(41),oldBuiltin.getTime(),oldLexical.getTime(),oldLexicalMain()];
}
