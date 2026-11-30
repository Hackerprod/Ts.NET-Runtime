let t = "";
function key(mark: string): any {
    return { toString: () => { t += mark; return "slot"; } };
}
export function main() {
    t = "";
    const obj: any = { slot: 7, "TypeSharp.VM.Memory.TsObject": 20 };
    const callObj: any = { slot: () => 12, "TypeSharp.VM.Memory.TsObject": () => 3 };
    let ordinary: any = obj[key("R")];
    obj[key("W")] = 8;
    let add: any; try { add = (obj[key("A")] += 1); } catch (e) { add = "caught"; }
    let inc: any; try { inc = obj[key("U")]++; } catch (e) { inc = "caught"; }
    let called: any; try { called = callObj[key("C")](); } catch (e) { called = "caught"; }
    let optional: any; try { optional = callObj[key("O")]?.(); } catch (e) { optional = "caught"; }
    let castCall: any; try { castCall = (callObj[key("B")] as any)(); } catch (e) { castCall = "caught"; }
    let tag: any; try { tag = callObj[key("T")]`tag`; } catch (e) { tag = "caught"; }
    return [ordinary, obj.slot, obj["TypeSharp.VM.Memory.TsObject"], add, inc, called, optional, castCall, tag, t];
}
