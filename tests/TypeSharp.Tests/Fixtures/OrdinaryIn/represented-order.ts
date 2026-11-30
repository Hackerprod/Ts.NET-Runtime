let trace = "";
function value(): any { trace += "R"; return undefined; }
function key(prefer: boolean): any {
  trace += "K";
  return {
    plain: "slot",
    toString: function() { trace += "C"; return prefer ? this.plain : {}; },
    valueOf: () => { trace += "V"; return "fallback"; }
  };
}
export function main() {
  trace = "";
  const a = key(true) in { slot: value() };
  const b = key(false) in { fallback: value() };
  const c = key(true) in { other: value() };
  const d = ({toString: () => 13}) in {"13": undefined};
  const e = ({toString: () => 123n}) in {"123": undefined};
  return [a, b, c, d, e, trace];
}
