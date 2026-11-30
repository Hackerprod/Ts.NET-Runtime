export function main(): any {
    const madeHigh = String.fromCharCode(0xD800);
    const madeLow = String.fromCharCode(0xDC00);
    const replacement = "\uFFFD";
    return [madeHigh in {"\uD800": 1}, madeLow in {"\uD800": 1}, replacement in {"\uD800": 1}];
}
