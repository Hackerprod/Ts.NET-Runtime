export function main(): any {
    const key = "";
    const lower = "a\u0000B";
    const upper = "A\u0000B";
    return [key in {}, key in {"": undefined}, lower in {"a\u0000B": 1}, upper in {"a\u0000B": 1}];
}
