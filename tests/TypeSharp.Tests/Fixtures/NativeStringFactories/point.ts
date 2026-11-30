export function main(): any {
 const s=String.fromCodePoint(0, 0xFFFF, 0xD800, 65, 0x10000, 0x10FFFF);
 return [String.fromCodePoint().length,s.length,s.charCodeAt(2),s.charCodeAt(4),s.charCodeAt(5),s.codePointAt(4),s.codePointAt(5),s.codePointAt(6)];
}
