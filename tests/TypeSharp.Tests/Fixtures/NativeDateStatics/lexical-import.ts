import { Date as Other } from "./lexical-other.ts";
export function imported() {
    const intrinsic = Date.parse("1970-01-01");
    const p = Other.parse;
    return [Other.now(1), p(2), Other.UTC(3), intrinsic];
}
