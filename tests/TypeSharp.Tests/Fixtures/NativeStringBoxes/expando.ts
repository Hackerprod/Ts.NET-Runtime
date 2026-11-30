function old(x:any):string { return "old"+this[0]; }
function next(x:any):string { return "new"+this[0]; }
export function main():any { const b:any=new String("Q"); b.extra=old; let log=""; const recv=()=>{log+="R";return b;}; const arg=()=>{log+="A";b.extra=next;return 0;}; const a=recv().extra(arg()); return [log,a,b.extra(0)]; }
