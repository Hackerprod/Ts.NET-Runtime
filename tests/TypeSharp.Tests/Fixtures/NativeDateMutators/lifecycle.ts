export function mutationMain(): any {
  const box: any = new Date(5);
  const typed = new Date(0);
  const plain: any = { setTime: function (n: number): number { return n + 100; } };
  function site(receiver: any, n: number): number { return receiver.setTime(n); }
  box.run = typed.setTime;
  const key: string = "run";
  const a: any[] = [site(plain,9),site(box,10),(box[key](11) as any),box.run(12),typed.setUTCSeconds(2),box.getTime()];
  const current = new Date(box);
  box.setTime = function (n: number): number { return (this as any).getTime() + n; };
  const b = box.setTime(1);
  delete box.setTime;
  return [a,b,site(box,13),box.valueOf(),current.getTime(),typed.toISOString(),JSON.stringify(box)];
}
