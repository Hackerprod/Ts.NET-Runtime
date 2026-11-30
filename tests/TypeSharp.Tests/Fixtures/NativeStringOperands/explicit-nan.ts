class Parent { valueOf():number {return 0;} }
class Child extends Parent { valueOf():number {return 2;} }
export function main():any {
 const x:any=new Child();
 const value="A".charCodeAt(x);
 return [Number.isNaN(value),"A".codePointAt(x)===undefined,"A".at(x)===undefined];
}
