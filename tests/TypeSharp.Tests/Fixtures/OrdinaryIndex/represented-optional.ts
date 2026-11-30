let trace = "";
function receiver(use: boolean): any { trace += "R"; return use ? { slot: 6 } : null; }
function key(): any { trace += "K"; return { toString: () => { trace += "C"; return "slot"; } }; }
export function main() {
  trace = "";
  const short = receiver(false)?.[key()];
  const hit = receiver(true)?.[key()];
  return [short, hit, trace];
}
