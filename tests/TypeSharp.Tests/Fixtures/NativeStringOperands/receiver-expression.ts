export function main():any {
 let counter=0;
 const left:any={letter:"A", toString:function(){return this.letter;}};
 left.letter="B";
 const right:any={valueOf:()=>{counter=counter+1;return counter;}};
 const invalid:any={valueOf:42,toString:()=>"1"};
 const S:any=String;
 return [S(left),S(),"XYZ".charAt(right),"XYZ".charAt(right),"XYZ".charAt(invalid),counter];
}
