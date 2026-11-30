export function main() {
    return ["1e+21" in {1e21: 1}, "1E+21" in {1e21: 1}, "1e+21" in {"1e+21": 1}];
}
