export function main() { const o = {tag: function(p: any) { return p[0]; }}; return (o?.tag)`foo`; }
