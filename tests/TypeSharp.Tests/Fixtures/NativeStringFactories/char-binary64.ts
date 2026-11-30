export function main(): any {
 const x = String.fromCharCode(65, 65536, -1, -1.9, 65537, 4294967361.0, 0xD83D, 0xDE00);
 return [String.fromCharCode().length,x.length,x.charCodeAt(0),x.charCodeAt(1),x.charCodeAt(2),x.charCodeAt(3),x.charCodeAt(4),x.charCodeAt(5),x.charCodeAt(6),x.charCodeAt(7),x.codePointAt(6)];
}
