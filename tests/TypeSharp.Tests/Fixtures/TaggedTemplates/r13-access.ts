let t="";
class Box {
  label = "base";
  protected get tag(): any { t+="G"; return function(p:any,n:number) { t+="T"; return [this.label,p[0],n]; }; }
  private method(p:any,n:number) { t+="M"; return [this.label,p[0],n]; }
  run(o:Box) {
    (o as any).method=function(p:any,n:number){t+="O"; return n;};
    return [o.tag`x${sub()}`, o.method`x${sub()}`, t];
  }
}
function sub(){t+="S";return 7;}
export function main(){return new Box().run(new Box());}
