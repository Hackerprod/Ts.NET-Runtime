type Label = `aa${string}`;
type One = `\x41`;
export function main(): any { const one: One = "A"; const label: Label = "aaB"; return [one, label, `outer${`inner${7}`}`]; }
