export function main(): any {
    const sentinel: any = {};
    let events = "";
    const fallback: any = {
        toString: function() {
            events = events + "T";
            this.valueOf = () => { events = events + "N"; return "b"; };
            return {};
        },
        valueOf: () => { events = events + "O"; return "a"; }
    };
    const throwing: any = {
        toString: function() { events = events + "X"; throw sentinel; },
        valueOf: function() { events = events + "W"; return "a"; }
    };
    const has = fallback in {b: undefined};
    let identity = false;
    try { const unused = throwing in {a: undefined}; }
    catch (e: any) { identity = e === sentinel; }
    return [has, identity, events];
}
