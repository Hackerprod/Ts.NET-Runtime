type Clock = Date;
export function main() {
  const genuine: Clock = new Date(15);
  function inner() {
    class Date {
      constructor(n: number) {}
      setUTCSeconds(n: number) {return n+700;}
    }
    const x: Date = new Date(42);
    const y: any = x;
    return [x.setUTCSeconds(5), y.setUTCSeconds(6), Number(y)];
  }
  return [genuine.getTime(), inner(), genuine.getTime()];
}
