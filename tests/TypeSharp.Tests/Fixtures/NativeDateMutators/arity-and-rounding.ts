export function main(): any {
  const a: any = new Date(10101);
  const typed = new Date(10101);
  const short = typed.setUTCSeconds(3);
  const explicit = typed.setUTCSeconds(3, undefined);
  let trace = "";
  const later = { valueOf: function (): number { trace += "C"; return 4; } };
  function extra(): any { trace += "E"; return { valueOf: function (): number { trace += "!"; return 1; } }; }
  const none = a.setTime();
  const signed = a["setTime"](-1.75, extra());
  const positive = a["setTime"](...[5.75], extra());
  const zeroHours = a.setUTCHours();
  a.setTime(0);
  const nonfinite = a.setUTCHours(Infinity, later, 2, 1, extra());
  const monthRound = a.setUTCFullYear(-12009599006321324, 144115188075855900, 1);
  return [short,explicit,none,signed,positive,zeroHours,nonfinite,monthRound,a.getTime(),trace];
}
