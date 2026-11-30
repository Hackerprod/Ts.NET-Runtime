export function main():any {
 const nums:number[]=[65,66];
 return [String.fromCharCode(...nums),String.fromCodePoint(...nums)];
}
