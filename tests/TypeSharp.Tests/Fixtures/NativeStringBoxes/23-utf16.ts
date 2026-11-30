
export function main():any { const b:any=new String("A😀Z"); const head:any=b[1]; const trail:any=b["2"]; return [b.length,b[0],b[3],b[4],head?.charCodeAt(0),trail?.charCodeAt(0),b["01"],b[-0],b["-0"]]; }
