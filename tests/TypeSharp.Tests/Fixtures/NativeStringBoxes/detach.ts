export function main():any { const b:any=new String("Q"); const t=b.toString; const v=b.valueOf; let log=""; try { t(); } catch(e) { log+="t"; } try { v(b); } catch(e) { log+="v"; } return log; }
