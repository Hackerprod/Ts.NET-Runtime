export function main(): any {
    const high = "\uD800";
    const low = "\uDC00";
    const replacement = "\uFFFD";
    return [high in {"\uD800": 1}, low in {"\uD800": 1}, replacement in {"\uD800": 1}];
}
