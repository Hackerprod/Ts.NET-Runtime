
export function main():any { const a:any[]=[new String(),new String(undefined),new String(null),new String(15),new String(true),new String(new String("Z"))]; return [a[0].length,a[1].length,a[2].length,a[3].length,a[4].length,a[5].length]; }
