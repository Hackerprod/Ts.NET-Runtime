let calls=0;
export function main(): any {
    const a = new Uint8Array([10,20,30,40]);
    const o:any = {
        valueOf: () => {
            calls++;
            if (calls === 1) return 258;
            if (calls === 2) return 1;
            return 3;
        }
    };
    const result=a.fill(o,o,o);
    return [a,result===a,calls===3];
}
