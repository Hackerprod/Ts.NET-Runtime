export function controlMain(): any {
  const date = new Date(-1);
  return [date.getTime(), date.getUTCSeconds(), date.getUTCMilliseconds()];
}
