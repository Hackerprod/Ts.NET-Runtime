let t="";
class Box {
  label="base";
  private method(p:any,n:number){ t+="M"; return [this.label,p[0],n]; }
  get tag():any{ t+="G";return this.method; }
}
function run(o:Box) { return [o.tag`x${sub()}`,t]; }
function sub(){t+="S";return 7;}
export function main(){return run(new Box());}
