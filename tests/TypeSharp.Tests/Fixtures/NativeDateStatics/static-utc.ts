export function main() {
    return [
        Date.UTC(), Date.UTC(1970), Date.UTC(1970, undefined), Date.UTC(1970, 0, undefined),
        Date.UTC(-0.5), Date.UTC(99.9), Date.UTC(-1), Date.UTC(100), Date.UTC(2000, -1, 0),
        Date.UTC(2000, 12, 1), Date.UTC(2000, 1, 29), Date.UTC(1900, 1, 29),
        Date.UTC(1970, 0, 1, -1), Date.UTC(1970, 0, 1, 0, 0, 60),
        Date.UTC(-271821, 2, 51), Date.UTC(-271821, 3, 19, 23, 59, 59, 999),
        Date.UTC(275760, 9, -17), Date.UTC(275760, 8, 13, 0, 0, 0, 1),
        Date.UTC(1970, 0, 1, 0, 0, 100000000000001, -100000000000000000),
        1 / Date.UTC(1970, 0, 1, -0.5, -0.5, -0.5, -0.5)
    ];
}
