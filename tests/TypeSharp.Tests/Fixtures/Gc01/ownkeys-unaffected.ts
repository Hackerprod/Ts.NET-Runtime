function main() {
    function inner(): int32 { let operand: int32 = 220; return operand - 199; }
    let {a,...copy} = {a: 21, b: 42};
    let b: int32 = copy.b;
    let c: int32 = a;
    return b + inner() - c;
}
