let seen = "";
function sub() { seen += "S"; return 1; }
export function main() { try { const tag: any = 42; tag`x${sub()}`; } catch(e: any) { return [seen,e.name]; } return [seen,"uncaught"]; }
