export function main() {
    const n: any = Date.UTC;
    return [n(), n(undefined), n(1970), n(1970, 0), n(1970, undefined), n(1970, 0, undefined), n(0), n(99), n(-1), n(100), n(-0.5)];
}
