export function main(): any {
    const paired = "\uD800\uDC00";
    const madePair = String.fromCharCode(0xD800, 0xDC00);
    const madeHigh = String.fromCharCode(0xD800);
    const madeLow = String.fromCharCode(0xDC00);
    const replacement = "\uFFFD";
    const wrongPair = "\uD800\uDC01";
    return [paired in {"\uD800\uDC00": undefined}, madePair in {"\uD800\uDC00": undefined},
            madeHigh in {"\uD800\uDC00": 1}, madeLow in {"\uD800\uDC00": 1},
            replacement in {"\uD800\uDC00": 1}, wrongPair in {"\uD800\uDC00": 1},
            madeHigh in {"\uFFFD": 1}, madeLow in {"\uFFFD": 1}, replacement in {"\uFFFD": 1}];
}
