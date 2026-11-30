export function main() {
    return [Date.UTC(2000, 1, 29), Date.UTC(1900, 1, 29), Date.UTC(2001, -1, 0, -1, 61, -1, -1), Date.UTC(1970.99, 0.99, 1.99, 0.99, 0.99, 0.99, 0.99),
        Date.UTC(275760, 8, 13), Date.UTC(275760, 8, 13, 0, 0, 0, 1),
        Date.UTC(-271821, 3, 20), Date.UTC(-271821, 3, 20, 0, 0, 0, -1)];
}
