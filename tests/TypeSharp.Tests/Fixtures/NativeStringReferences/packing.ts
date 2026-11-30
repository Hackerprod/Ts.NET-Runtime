let trace: string = "";
class Parent {
    valueOf(): number { trace += "N"; return 1; }
}
class Child extends Parent {}
function receiver(): "ZAX" { trace += "R"; return "ZAX"; }
function selector(): "slice" { trace += "K"; return "slice"; }
function pack(value: any): any[] { trace += "P"; return [value]; }
function trailing(): number { trace += "A"; return 2; }

export function main(): any {
    const s = "ZAX";
    const empty: any[] = [];
    const one: any[] = ["?"];
    const result = receiver()[selector()](...pack(new Child()), trailing());
    const own = {toString: () => { trace += "s"; return "A"; }};
    const found = s["includes"](...pack(own));
    const sentinel: any = {tag: "sentinel"};
    const boom = {toString: () => { trace += "!"; throw sentinel; }};
    const later = {toString: () => { trace += "X"; return "bad"; }};
    let exact = false;
    try { s.concat(...pack(boom), later); } catch (e: any) { exact = e === sentinel; }
    return [result, found, exact, trace, s["concat"](...empty, ...one, "!", ...one),
        s["slice"](...empty, -2, undefined), s.replace(...["A"], "b"),
        s["split"](...["A"], 2), s.charAt(...empty), s["charAt"](undefined),
        s["at"](...[90]), "  a  ".trim(...empty), s["toLowerCase"](...empty)];
}
