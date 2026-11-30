import { borrowedNow, borrowedParse, borrowedUtc } from "./clock-export.ts";
const saved: any = borrowedNow();
export function sample(): any { return saved(); }
export function values() {
    return [saved === Date.now, borrowedParse() === Date.parse, borrowedUtc() === Date.UTC,
        borrowedParse()?.(...["1970-01-01"]), borrowedUtc()(...[1970, 0, 2])];
}
