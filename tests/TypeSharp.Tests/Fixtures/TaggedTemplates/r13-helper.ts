let t="";
class Box {
  label = "base";
  method(p:any,n:number) { t+="M"; return [this.label,p[0],n]; }
  get tag(): any { t+="G"; return helper(this); }
}
function helper(x:Box){t+="H"; return x.method;}
function run(x:Box){return [x.tag`x${sub()}`,t];}
function sub(){t+="S";return 7;}
export function main(){return run(new Box());}
