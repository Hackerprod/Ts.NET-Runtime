export function main(): any {
  const lone = `\uD800`;
  return [lone.length, lone.charCodeAt(0), `\uDC00${1}`.charCodeAt(0)];
}
