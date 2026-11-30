export function main(): any {
    const readonly = 3;
    const key = "readonly";
    return key in {readonly};
}
