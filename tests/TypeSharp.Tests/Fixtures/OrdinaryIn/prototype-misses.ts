function query(s: string): any {
 try { return s in {}; } catch(e: any) { return e.name; }
}
function shadow(s: string): any {
 return s in {constructor: undefined, toString: undefined, toLocaleString: undefined, valueOf: undefined, hasOwnProperty: undefined, isPrototypeOf: undefined, propertyIsEnumerable: undefined, __defineGetter__: undefined, __defineSetter__: undefined, __lookupGetter__: undefined, __lookupSetter__: undefined};
}
export function main(): any {
 return [query("constructor"),query("__proto__"),query("toString"),query("toLocaleString"),query("valueOf"),query("hasOwnProperty"),query("isPrototypeOf"),query("propertyIsEnumerable"),query("__defineGetter__"),query("__defineSetter__"),query("__lookupGetter__"),query("__lookupSetter__"),query("ToString"),query("other"),shadow("constructor"),shadow("toString"),shadow("__lookupSetter__")];
}
