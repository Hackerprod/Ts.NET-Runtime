
export function main():any { const obj:any={toString:()=>({}),valueOf:()=>({})}; try { const b:any=new String(obj); return ["live",b.length]; } catch(e){return [(e as any).name];} }
