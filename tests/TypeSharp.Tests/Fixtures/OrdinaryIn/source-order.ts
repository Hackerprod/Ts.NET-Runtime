let events = "";
function mark(s: string): number { events = events + s; return 1; }
function select(): any { events = events + "L"; return { toString: function() { events = events + "C"; return "a"; } }; }
export function main(): any { const has = select() in {a: mark("A"), b: mark("B"), c: mark("D")}; return [has, events]; }
