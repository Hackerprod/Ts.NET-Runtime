export function makeOldBuiltin(): any { return new Date(11); }
export function oldBuiltinMain(): any {
  const d: any = makeOldBuiltin();
  return [d.getTime(),d.toISOString(),JSON.stringify(d)];
}
