export function main() {
  const key: any = "inherited";
  return key in {__proto__: {inherited: 7}};
}
