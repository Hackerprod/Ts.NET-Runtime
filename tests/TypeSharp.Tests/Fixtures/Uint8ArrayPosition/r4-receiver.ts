let trace="";
export function main(): any {
    const a = new Uint8Array([7,9]);
    let hook: any;
    hook = {
        valueOf: function(...parts: any[]): number {
            if (this === hook && parts.length === 0) { trace += "Y"; return -1; }
            trace += "N";
            return 0;
        }
    };
    return [a.at(hook),trace];
}
