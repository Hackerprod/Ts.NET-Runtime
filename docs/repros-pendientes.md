# Repros de los pendientes

Cada sección completa una fila de [`ROADMAP.md`](../ROADMAP.md#pendientes-abiertos).

## Cómo ejecutar

- Un caso de un solo archivo se ejecuta con `dotnet run --project src/TypeSharp.Hosting -c Release -f net8.0 -- C:/ruta/app.ts main`.
- Un caso con varios archivos, cuota o funciones del host necesita un programa que use `TypeSharpRuntimeBuilder`, `AddSourceDirectory` e `InvokeAsync<object>("app", "main")`.
- "Cuota de 100 KB" significa `ConfigureLimits(l => l.MaximumMemoryBytes = 102400)`.
- Lo cargado se lee por reflexión en el campo privado `_interpreter` de `TypeSharpRuntime`, propiedad `Heap.LogicalBytes`, y lo retenido con `GC.GetTotalMemory(true)` antes y después de la llamada.
- Las funciones del host se registran con `RegisterHostFunction("h", nombre, args => ...)` y el script las llama por su nombre.
- Todo proceso se ejecuta con límite de tiempo y con `DOTNET_GCHeapHardLimit=0x20000000` (ver [`HANDOFF.md`](../HANDOFF.md)).

## Medición en SKYNET (2026-12-07)

Resumen: con el motor en `4402a41` y SKYNET `d14a14c`, ninguna clase silenciosa (RT-77, RT-96, RT-137, RT-138, RT-143, RT-152) produce un valor erróneo en `GC/570` ni en Backends de producción, y de las clases que no compilan solo RT-144 nos afectaba, con un workaround (9 sitios con `as unknown[]` tras `Array.isArray` en `battlerite`); RT-144 está cerrada (sin los casts, `compile` da 3/0 y `tests/vm` 3564/0 con el motor de RT-144 sobre SKYNET `57f2782`; quitarlos es un commit de SKYNET) y ninguna clase que no compila nos afecta ya; el resto de las filas queda `No nos afecta` y sigue abierto.
Método: sonda temporal en el binder (nunca en el repositorio) que registra cada ruta silenciosa con módulo, línea y tipos al compilar las 48 imágenes de `GC/570` (copia fresca, 125 funciones del host simuladas), `compile` de `battlerite`, `tbh` y `_selftest` y las 57 `.ts` de `tests/vm` (`test` 3564 pasan, 0 fallan), más un scan con tipos de `tsc` 5.6.3 (casts, `!`, `toString`, `toFixed`, `??=`, uniones, `instanceof`, `Array.isArray`, `typeof`). Para repetirlo hay que reponer la sonda en el binder y ejecutar el arnés de SKYNET (`VmHarness compile` y `test`) y la compilación de `GC/570` contra ese motor.

## RT-13e

```ts
export function main(): string {
  const t: [string, (n: number) => number] = ["a", (n: number) => n * 2];
  const [k, f] = t;
  const x: number = k;
  return String(x) + f(2);
}
```

`tsc` da `TS2322`; el motor compila y devuelve `a4`.

## RT-30

```ts
// app.ts
import { make } from "./other";
class Box { a(): number { return 1; } }
export function main(): string { return String(new Box().a() + make()); }
// other.ts
class Box { b(): number { return 2; } }
export function make(): number { return new Box().b(); }
```

Node devuelve `3`; `BuildAsync` lanza `Class 'Box' is declared in both ...`.

## RT-56

Son tres entradas generadas, cada una en un proceso aparte porque el desbordamiento lo cierra:

```js
const suma = "export function main(): string { const x = 1; return String(" + Array(600).fill("x").join("+") + "); }";
const parentesis = "export function main(): string { return String(" + "(".repeat(300) + "1" + ")".repeat(300) + "); }";
const cadena = "export function main(): string { const x = -1; if (x === 9999) { return \"0\"; }" +
  Array.from({ length: 1000 }, (_, i) => " else if (x === " + (i + 1) + ") { return \"y\"; }").join("") + " return \"end\"; }";
```

- En el hilo principal de un proceso Release net8, las tres terminan el proceso con `Stack overflow` en el parser o el binder.
- Funcionan 300 términos, 100 paréntesis y 600 `else if`.

## RT-65

```ts
export function main(): string { const x: any = new Set([1, 2]); const [a, b] = x; return a + "," + b; }
```

```ts
function* g() { yield 1; yield 2; }
export function main(): string { const [a, b] = g(); return a + "," + b; }
```

Node devuelve `1,2` en ambos; el motor devuelve `0`, porque los dos enlaces son `undefined` y la suma cae en RT-77.

## RT-74

| Entrada (cuerpo de `main`, salvo la clase) | Node | Motor |
| --- | --- | --- |
| `const e = new Error("x"); Error.captureStackTrace(e); return e.message;` | `x` (`tsc` sin tipos de Node da `TS2339`) | `Undefined symbol: 'Error'` |
| `const e = new AggregateError([new Error("a")], "m"); return e.message + " " + e.errors.length;` | `m 1` | `No member 'message' on type 'AggregateError'` |
| `class A { v: boolean; constructor() { this.v = new.target === A; } }` y `return String(new A().v);` | `true` | `Expected identifier, got Dot` |

## RT-75

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `let s = ""; for (const c of "ab") s += c + "."; return s;` | `a.b.` | `for...of requires an iterable value, got ''ab''` |
| `const t: [number, string] = [1, "b"]; let s = ""; for (const v of t) s += v; return s;` | `1b` | `for...of requires an iterable value, got '[number, string]'` |
| `const f = new Float32Array(2); return String(f.length);` | `2` | `Float32Array is not supported yet` |

## RT-77

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `const u: any = undefined; const a: any = 30; return String(a + u);` | `NaN` | `30` |
| `const x: any = 1; const u: any = undefined; return "a" + x + "b" + u;` | `a1bundefined` | `0` |
| `const o: any = {}; return String(o.q - 5);` | `NaN` | `-5` |
| `const r: Record<string, number> = {}; return String(r["k"] + 1);` | `NaN` | `1` |
| `const a: number[] = []; return String(a[5] + 1);` | `NaN` | `1` |
| `const a: any[] = [63, 64, 65, undefined]; let t = ""; for (const x of a) { t += String(x <= 64) + ","; } return t;` | `true,true,false,false,` | `true,true,false,true,` |

Las dos últimas filas tienen tipo estático y `tsc` las admite.

Los elementos de un `unknown` estrechado a `any[]` por `Array.isArray` (RT-144) y el `for...of` sobre `any[]` (RT-75) llegan a las mismas rutas; los mismos programas con `v: any` o con un índice sobre `any[]` dan lo mismo en `f4d27a1`, así que no hay una clase silenciosa nueva. Cada fila usa `const u: unknown = [...]; let t = ""; if (Array.isArray(u)) { for (const x of u) t += String(OPERACIÓN) + ","; } return t;`:

| `OPERACIÓN` con el valor | Node | Motor |
| --- | --- | --- |
| `x \| 0` con `[4294967296, 7, 2147483648]` | `0,7,-2147483648,` | `4294967296,7,2147483648,` |
| `x * 4294967296` con `[4294967296, 2, 0.5]` | `18446744073709552000,8589934592,2147483648,` | `0,8589934592,0,` |
| `x << 1` con `[1073741824, 4294967296]` | `-2147483648,0,` | `2147483648,8589934592,` |
| `x == 1` con `["1", 1, true]` | `true,true,true,` | `false,true,false,` |

Un `any[]` pasa sin comprobar a un `number[]` (también un `any`, igual que antes): `function sum(x: number[]): number { let t = 0; for (let i = 0; i < x.length; i++) { t = t + x[i]; } return t; } const u: unknown = ["1", "2"]; return Array.isArray(u) ? String(sum(u)) : "n";` da `0` y node `012`. Suman, comparan y dividen bien (`t += x`, `x + 1`, `x / 2`, `x >>> 0`, `x * 65536`, `Math.max`, `sort((a, b) => a - b)`) y siguen igual a node en las 22 formas que se probaron.

## RT-79

```ts
interface U { id: number; name: string }
export function main(): string { const p: Partial<U> = { id: 1 }; return String(p.id); }
```

Node devuelve `1`; el motor da `Type mismatch: cannot assign Object to Partial` y `No member 'id'`.

## RT-89

| Entrada | `tsc` | Motor |
| --- | --- | --- |
| `interface A { x: number; y: number }`, `interface B { x: number }` y `const b: B = { x: 1 }; const a: A = b; return String(a.y);` | `TS2741` | devuelve `undefined` |
| `function f(x: Foo<number>): string { return "compiled"; }` y `const a: any = 1; return f(a);` | `TS2304` | devuelve `compiled` |
| `interface A { a?: number }` y `const x: A = 5; return "compiled";` | `TS2559` | devuelve `compiled` |

## RT-92

| Entrada | `tsc` | Motor y node sin comprobar tipos |
| --- | --- | --- |
| `interface R { readonly v: number }` y `const r: R = { v: 1 }; r["v"] = 2; return String(r.v);` | `TS2540` | `2` |
| misma interfaz y `const r: R = { v: 1 }; [r.v] = [3]; return String(r.v);` | `TS2540` | `3` |
| `interface R { readonly v?: number }` y `const r: R = { v: 1 }; delete r.v; return String(r.v);` | `TS2704` | `undefined` |
| `const a: readonly number[] = [1]; a[0] = 5; const b: number[] = a; b.push(2); return a.join();` | `TS2542`, `TS4104` | `5,2` |

## RT-96

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `const n: number[] = [1, 2]; return "" + n;` | `1,2` | `TypeSharp.VM.Memory.TsArray` |
| ``const s: string[] = ["a", "b"]; return `${s}`;`` | `a,b` | `TypeSharp.VM.Memory.TsArray` |
| `const a = JSON.parse("[1,2]"); return "" + a;` | `1,2` | `TypeSharp.VM.Memory.TsArray` |
| `const o: any = { obj: { a: 1 } }; return "k:" + o.obj;` | `k:[object Object]` | `k:TypeSharp.VM.Memory.TsObject` |
| `const n: number[] = [1, 2]; return n.toString();` | `1,2` | `No member 'toString' on type 'number[]'` |

`String(a)` sobre esos valores sí imprime los elementos.

## RT-98

| Entrada | Node | Motor |
| --- | --- | --- |
| `class C { #s = 1; v = 2; }` y `return JSON.stringify(new C());` | `{"v":2}` | `{"?private:C:s":1,"v":2}` |
| `class C { a = 1; }` y `const x: any = new C(); return String(delete x.q);` | `true` | `false` |
| `const o: any = JSON.parse("{\"a\":1}"); return String(delete o.zz);` | `true` | `false` |

```ts
function one(): string { class L { who(): string { return "one"; } } return new L().who(); }
function two(): string { class L { who(): string { return "two"; } } return new L().who(); }
export function main(): string { return one() + "," + two(); }
```

Node devuelve `one,two`; el motor, `one,one`.

## RT-99

```ts
class B { s = ""; constructor() { this.s = this.show(); } show(): string { return "b"; } }
class D extends B { n: number = 5; show(): string { return (this.n + 1) + " " + typeof this.n; } }
export function main(): string { return new D().s; }
```

Node devuelve `NaN undefined`; el motor, `1 number`.

## RT-103

```ts
class B { m(): string { return "method"; } set(): void { this.m = () => "f"; } }
export function main(): string {
  const b = new B(); b.set();
  const c = new B(); c.m = () => "g";
  const a: any = b;
  return b.m() + "," + c.m() + "," + a.m();
}
```

Node devuelve `f,g,f`; el motor, `method,method,method`.

## RT-104

| Entrada | Node | Motor |
| --- | --- | --- |
| `interface I { m(): number }`, `class C implements I { m: () => number = () => 1; }` y `const i: I = new C(); return String(i.m());` | `1` | `cannot assign C to I` |
| `abstract class A { abstract m(): number }`, `class C extends A { m: () => number = () => 2; }` y `const a: A = new C(); return String(a.m());` | `2` | `Class 'C' must implement abstract method 'm'` |
| la misma `A`, `abstract class M extends A { m(): number { return 3; } }`, `class C extends M {}` y `const a: A = new C(); return String(a.m());` | `3` | `Class 'C' must implement abstract method 'm'` |

## RT-105

Cuota de 100 KB.

```ts
const keep: string[] = [];
export function main(): string { const big = "x".repeat(40000); for (let i = 0; i < 20; i++) keep.push(big + i); return String(keep.length); }
```

Devuelve `20`, carga 320 bytes y retiene 1,6 MB.

## RT-106

- Se establece leyendo `GameCoordinatorProtoCodec.CreateFromTs`, `CreateArrayFromTs` y `Encode` en `SKYNET server/Services/GameCoordinator`.
- Un arreglo con N referencias a una carga grande se copia N veces en objetos y bytes del host sin ningún tope de tamaño.
- No se reproduce a tamaño real, porque su efecto es agotar la memoria.

## RT-107

Cuota de 100 KB, con `reenter` registrada como `runtime.Invoke("noop")`.

```ts
function fill(): number { const a: number[] = []; for (let i = 0; i < 4000; i++) a.push(i); return a.length; }
export function noop(): number { return 0; }
export function main(): string { let n = 0; for (let k = 0; k < 4; k++) { n += fill(); reenter(); } return String(n); }
export function control(): string { let n = 0; for (let k = 0; k < 4; k++) n += fill(); return String(n); }
```

`main` devuelve `16000` y `control` lanza `Memory limit exceeded while growing an Array`.

## RT-108

Cuota de 100 KB.

```ts
const keep: Record<string, number> = {};
export function main(): string { for (let i = 0; i < 20000; i++) keep["k" + i] = i + 0.5; return "ok"; }
```

Devuelve `ok`, carga 144 bytes y retiene 2,2 MB.

## RT-109

Cuota de 100 KB.

```ts
function* g() { yield 1; }
const keep: any[] = [];
export function main(): string { for (let i = 0; i < 2000; i++) keep.push(g()); return String(keep.length); }
```

Devuelve `2000`, carga 16 448 bytes (el arreglo) y retiene 4,5 MB.

## RT-113

Cuota de 1 MB, con `mem` registrada para anotar `GC.GetTotalMemory(true)`.

```ts
const data: number[] = [];
function walk(d: number): void { for (const v of data) { if (d < 200) walk(d + 1); else mem(); break; } }
export function main(): string { for (let i = 0; i < 5000; i++) data.push(i); mem(); walk(0); return "ok"; }
```

Devuelve `ok`, carga 64 KB y la memoria entre las dos anotaciones crece 8 MB.

## RT-116

`ExecutionTimeout` de 100 ms.

```ts
export function main(): string { const x = (1n << 500000n) - 1n; const s = String(x); return String(s.length); }
```

- La llamada lanza `OperationCanceledException` a los 540 ms, cuando la conversión a texto ya terminó.
- Por lectura de código, tampoco se interrumpen una sola llamada de .NET (ordenar claves, `indexOf`, `includes`, `replace` y `split` de cadenas, invertir un arreglo, mayúsculas, minúsculas y normalización), multiplicar, dividir, leer y formatear `BigInt`, una búsqueda en `Map`/`Set` (lineal), la conversión de argumentos y resultados del anfitrión, la construcción de `Uint8Array` y `JSON.parse` sin contexto, una coincidencia de expresión regular, una función síncrona del anfitrión y la compilación.
- `reverse` no consulta mientras escribe en el arreglo, y una llamada directa a `fill` o `splice` consulta en cada escritura y la cuenta como instrucción.

## RT-117

`cancelReenter` cancela el token de la llamada exterior y llama a `runtime.Invoke("count")`.

```ts
export function count(): number { let n = 0; for (let i = 0; i < 100000; i++) n++; return n; }
export function main(): string { cancelReenter(); return "outer"; }
```

- La llamada interior devuelve `100000` y la exterior lanza después `OperationCanceledException`.
- No reciben token `ImportAsync`, `BuildAsync`, `TsModuleManager`, la compilación, el canario, las fases de `ReloadAsync` (incluida la espera de su bloqueo; solo la lectura del fuente se cancela) ni la CLI.
- Una llamada reentrante no hereda el token de la exterior, y la conversión del resultado tampoco lo consulta.

## RT-118

Con `ConfigureLimits(l => l.ExecutionTimeout = TimeSpan.FromSeconds(-5))` o `TimeSpan.FromDays(100)`, `BuildAsync` termina bien, la primera llamada a cualquier función lanza `ArgumentOutOfRangeException` (`delay`) e `IsReusable` sigue verdadero.

## RT-119

- Se establece por lectura de código sobre las rutas sin contexto de `replace`, `replaceAll` y `split`, `NativeUrlSearchParams.cs`, `StringUppercaseExpansions.cs` y el producto de `BigInt`, que no comprueban los techos de `EngineCeilings`.
- Llegar al techo exige textos de cerca de mil millones de caracteres, así que no se reproduce a tamaño real.

## RT-120

```ts
function two(): number { return 2; }
export const first: number = two() - 1;
reenter();
export const second: number = two();
export function peek(): string { return String(first) + "," + String(second); }
export function main(): string { return peek(); }
```

Con `reenter` registrada como `runtime.Invoke("peek")`, la llamada interior devuelve `1,null` y `main` devuelve `1,2`.

## RT-121

Cuota de 100 KB.

| Cuerpo (con `const keep: any[] = [];` de módulo) | Resultado | Cargado y retenido |
| --- | --- | --- |
| `keep.push(new Array(100000)); return "ok";` | `ok` | 72 bytes y 0,9 MB |
| `const a: number[] = []; for (let i = 0; i < 2000; i++) a.push(i); for (let k = 0; k < 20; k++) keep.push(a.concat(a)); return "ok";` | `ok` | 16 KB y 0,7 MB |

## RT-122

Cuota de 100 KB.

| Cuerpo de `main` | Resultado | Cargado |
| --- | --- | --- |
| `const s = "x".repeat(4000); const a: string[] = []; for (let i = 0; i < 100; i++) a.push(s); return String(a.join("").length);` | `400000` | 1 KB |
| el mismo arreglo y `return String(JSON.stringify(a).length);` | `400301` | 1 KB |
| `return String(JSON.stringify(new Uint8Array(50000)).length);` | `488891` | 0 |

## RT-123

Cuota de 100 KB.

```ts
export function main(): string { let s = "x"; for (let i = 0; i < 18; i++) s = s + s; return String(s.length); }
```

Devuelve `262144` y carga 0.

## RT-124

Cuota de 100 KB.

```ts
const keep: Uint8Array[] = [];
export function main(): string { for (let i = 0; i < 20; i++) keep.push(new Uint8Array(40000)); return String(keep.length); }
```

Devuelve `20`, carga 320 bytes y retiene 0,8 MB.

## RT-125

Cuota de 100 KB.

| Cuerpo (con `const keep: any[] = [];` de módulo) | Resultado | Cargado y retenido |
| --- | --- | --- |
| `const o: any = {}; for (let i = 0; i < 200; i++) o["k" + i] = i; for (let k = 0; k < 100; k++) keep.push({ ...o }); return "ok";` | `ok` | 15 KB y 1,3 MB |
| `const a: number[] = []; for (let i = 0; i < 1000; i++) a.push(i); for (let k = 0; k < 20; k++) keep.push(new Set<number>(a)); return "ok";` | `ok` | 10 KB y 0,2 MB |
| `const s = new Set<number>(); for (let i = 0; i < 20000; i++) s.add(i); keep.push(s); return "ok";` | `ok` | 136 bytes y 0,7 MB |

## RT-127

```ts
// base.ts
log("base");
export const one = 1;
// a-b.ts
import { one } from "./base";
log("a-b");
export const x = one;
// a_b.ts
import { one } from "./base";
log("a_b");
export const y = one;
// app.ts
import { x } from "./a-b";
import { y } from "./a_b";
log("app");
export function main(): number { return x + y; }
```

- Node registra `base,a-b,a_b,app`; el motor registra `base,app,a_b,a-b,a_b,app`.
- Los nombres renombrados no empiezan por `$module_init_`, así que `Interpreter.Execute` vuelve a recorrer los inicializadores al ejecutar uno.
- Ocurre igual con `x/util.ts` frente a `x_util.ts` y con `a.b.ts` frente a `a_b.ts`.

## RT-128

```ts
// alpha.ts
export function who(): string { return "alpha"; }
// beta.ts
export function who(): string { return "beta"; }
// app.ts
import { who as a } from "./alpha";
import { who as b } from "./beta";
export function main(): string { return a() + b(); }
```

- `runtime.Invoke("who")` en procesos distintos devuelve unas veces `alpha` y otras `beta`.
- El orden de las funciones de la imagen enlazada también cambia entre procesos, porque se recorre un `ImmutableDictionary` con hash de cadenas aleatorio.
- `ExecuteWithGeneration` toma el primer módulo de la generación que contiene el nombre.

## RT-129

Con `ExecutionTimeout = TimeSpan.FromSeconds(-5)`, 20 000 llamadas fallidas a `InvokeAsync` con el token de un mismo `CancellationTokenSource` vivo retienen 2,9 MB, frente a 12 KB con un tiempo válido, porque `Deadline` en `Interpreter.cs` no libera la fuente enlazada si `CancelAfter` lanza.

## RT-130

```ts
// base.ts
reenter();
export const value = 1;
// app.ts
import { value } from "./base";
boom();
export function main(): number { log("main"); return value; }
```

- `boom` lanza, y `reenter` llama a `vm.Execute(imagen, "main", null, contexto)` con el mismo contexto y traga la excepción.
- La llamada exterior `vm.Execute(imagen, "main", null, contexto)` ejecuta `main` y devuelve `1`, donde la vía hospedada lanza `TypeSharpModuleInitializationException`.
- La imagen es la enlazada de la generación (`TypeSharpRuntime.GetInstalledLinkedModule`, interno).

## RT-131

```ts
const a: number[] = [];
for (let i = 0; i < 2000; i++) a.push(i);
export function joinB(): number { let n = 0; for (let k = 0; k < 100; k++) n += a.join(",").length; return n; }
export function jsonB(): number { let n = 0; for (let k = 0; k < 30; k++) n += JSON.stringify(a).length; return n; }
export function concatB(): number { let n = 0; for (let k = 0; k < 100; k++) n += a.concat(a).length; return n; }
```

| Función (Release net8, `DOTNET_TieredCompilation=0`, mediana) | `e88cef3` | `76663df` |
| --- | --- | --- |
| `joinB` | 11,1 ms | 13,2 ms |
| `jsonB` | 7,6 ms | 8,1 ms |
| `concatB` | 8,2 ms | 9,2 ms |

El costo viene de las consultas de cancelación y de la comprobación de techos dentro de los bucles nativos.

## RT-132

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `const a: number[] = [1, 2]; a.fill?.(7); return a.join();` | `7,7` | `Receiver is not an array, got number:int32` |
| `const a: number[] = [1, 2]; a.reverse?.(); return a.join();` | `2,1` | `Index was outside the bounds of the array.` |
| `const a: number[] = [1, 2]; return a.map?.((x: number) => x * 2).join() ?? "";` | `2,4` | `Function 'Array::map' not found` |
| `const a: any = [1, 2]; const r = a.push?.(3); return String(r) + "\|" + a.join();` | `3\|1,2,3` | `undefined\|1,2` |

`a?.fill(7)` sí ejecuta el método.

## RT-138

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `function mk(): any { return (x: number): number => x; } const g = mk(); return String(g.length);` | `1` | `undefined` |
| `const f = (x: number): number => x + 1; return String(f.length);` | `1` | `No member 'length' on type '(number) => number'` |

## RT-143

Causa: `InferGenericArguments` solo recorre arreglos, tuplas, `Record`, `Map`, `Promise`, funciones y tipos genéricos; no recorre uniones ni objetos anónimos, y `T` queda sin instanciar. El condicional lo contiene con una guarda (un parámetro de tipo sin instanciar en una rama conserva el tipo de la primera).

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `function run<T>(v: () => T): T { return v(); } const w = run(() => "s"); const n: number = w; return String(n);` | error TS2322 | `s` |
| `function must<T>(v: T | null): T { return v as T; } const w = must("s" as string | null); const n: number = w; return String(n);` | error TS2322 | `s` |
| `function wrap<T>(a: { v: T }): T { return a.v; } const w = wrap({ v: "s" }); const n: number = w; return String(n);` | error TS2322 | `s` |

Una corrección debe conservar estos casos, que compilan y dan el resultado de node con el motor actual:

| Cuerpo de `main` | Node |
| --- | --- |
| `function f<T>(x: T | undefined, d: T): T { return x === undefined ? d : x; } const o: { a?: number } = {}; return String(f(o.a, 3) + 1);` | `4` |
| `function f<T>(x: T | undefined): T | undefined { return x; } const o: { a?: string } = { a: "q" }; return String(f(o.a));` | `q` |
| `function f<T>(v: T | (() => T)): T { return typeof v === "function" ? (v as () => T)() : v; } return f(() => "a").toUpperCase();` | `A` |
| `function f<T>(...xs: (T | null)[]): number { return xs.length; } return String(f(1, null, 3));` | `3` |

## RT-160

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `const c = Math.random() > 2; const w: string \| number = c ? "a" : 1; return Array.isArray(w) ? String(w.length) : "n";` | `n` | `No member 'length' on type 'string \| number'` |
| `function f(w: Record<string, any> \| number[]): string { return Array.isArray(w) ? String(w.length) : "n"; } return f([1, 2]);` | `2` | `No member 'length' on type 'Record<string, any> \| number[]'` |
| `function f(v: readonly [number, string] \| string): string { if (!Array.isArray(v)) { return v.toUpperCase(); } return "arr"; } return f("s");` | `tsc` TS2339 | compila y da `S` (LENIENT, sin valor erróneo) |

## RT-161

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `const u: unknown = [1, 2]; return Array.isArray(u) === true ? String(u.length) : "n";` | `2` | `No member 'length' on type 'unknown'` |
| `const u: unknown = [1, 2]; switch (true) { case Array.isArray(u): return String(u.length); default: return "n"; }` | `2` | `No member 'length' on type 'unknown'` |
| `const a: unknown[] = [[1, 2]]; return Array.isArray(a[0]) ? String(a[0].length) : "n";` | `2` | `No member 'length' on type 'unknown'` |
| `const o: { v: unknown } \| undefined = { v: [1, 2] }; if (Array.isArray(o?.v)) { return String(o.v.length); } return "n";` | `2` | `No member 'length' on type 'unknown?'` |
| `const isArr = Array.isArray; const u: unknown = [1, 2]; return isArr(u) ? String(u.length) : "n";` | `2` | `No member 'length' on type 'unknown'` |

## RT-162

| Cuerpo de `main` (con la clase al inicio del módulo) | Node | Motor |
| --- | --- | --- |
| `class Array { static isArray(x: unknown): boolean { return true; } }` y `return [Array.isArray(1), Array.isArray([1])].join("\|");` | `true\|true` | `false\|false` |

## RT-163

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `type Tree = number \| Tree[]; function sum(t: Tree): number { return Array.isArray(t) ? t.reduce((a: number, x: Tree) => a + sum(x), 0) : t; } return String(sum([1, [2, [3]], 4]));` | `10` | `Failed to compile ... Recursive type alias 'Tree' cannot be resolved` |

## RT-164

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `function f(w: Promise<number> \| number[]): string { return Array.isArray(w) ? String(w.length) : "promise"; }` y `return [f([1, 2]), f(Promise.resolve(1))].join("\|");` | `2\|promise` | `Failed to compile ... Undefined symbol: 'Promise'` |

## RT-165

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `class MyArr extends Array<number> {}` y `const m = new MyArr(); m.push(1); return String(m.length);` | `1` | `Failed to compile ... No member 'push' on type 'MyArr'` |

## RT-166

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `function f(w: unknown[] \| string): string { return Array.isArray(w) ? String(w.length) : w.toUpperCase(); }` y `return [f([1, "a"]), f("s")].join("\|");` | `2\|S` | `Failed to compile ... Array element 1 has type '1', expected 'unknown[] \| string'` |

## RT-167

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `function f(o: { items?: unknown }): string { return Array.isArray(o.items) ? String(o.items.length) : "none"; }` y `return f({ items: [1] });` | `1` | `Failed to compile ... cannot assign 'unknown[]' to 'unknown?'` |

## RT-168

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `let v = 0; for (v of [1, 2]) { } return String(v);` | `2` | `Failed to compile ... Expected Semicolon, got OfKeyword 'of'` |

## RT-169

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `const xs = [10, 20]; let t = ""; for (const [i, x] of xs.entries()) { t += i + ":" + x + ","; } return t;` | `0:10,1:20,` | `Failed to compile ... No member 'entries' on type 'int32[]'` |

## RT-170

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `function f<T extends number \| number[]>(v: T): string { return Array.isArray(v) ? "arr" : "num"; }` y `return [f(1), f([1])].join("\|");` | `num\|arr` | `Failed to compile ... Type argument 'int32[]' does not satisfy constraint` |

## RT-171

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `function f(v: unknown): string { if (v === undefined) { v = [1]; } if (Array.isArray(v)) { return [0].map(() => v.length).join(","); } return "n"; }` y `return [f(undefined), f([1, 2])].join("\|");` | `1\|2` | `Failed to compile ... No member 'length' on type 'unknown'` |

## RT-145

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `const c = Math.random() > 2; const w = c ? [1] : ["x"]; return w.join(",");` | `x` | `No member 'join' on type 'int32[] \| string[]'` |
| `const s: string[] = ["x"]; const c = Math.random() > 2; const w = c ? s : [1]; let t = ""; for (const x of w) { t += x; } return t;` | `1` | `for...of requires an iterable value` |
| `class Box<T> { constructor(public v: T) {} get(): T { return this.v; } } const c = Math.random() > 2; const w = c ? new Box<number>(4294967296) : new Box(1); return String(w.get() + 1);` | `2` | `Operator '+' cannot be applied to types 'T' and '1'` |

## RT-146

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `interface Sh { kind: string; area(): number } class Sq implements Sh { kind = "sq"; side = 2; area(): number { return 4; } } const sh: Sh = { kind: "q", area: () => 3 }; const c = Math.random() > 2; const w = c ? sh : new Sq(); return w instanceof Sq ? "S" + w.side : w.kind;` | `S2` | `No member 'side' on type 'Sh'` |
| `interface Hd { name: string; run(x: number): string } const hd: Hd = { name: "q", run: (x: number) => "q" + x }; const c = Math.random() > 2; const w = c ? hd : { name: "d", run: (x: number) => "r" + x }; return w.run(1);` | `r1` | `Cannot return 'void' from function returning 'string'` |
| `class Man { legs = 2; walk(): string { return "man"; } } function g(a: Man | undefined): string { const w = a ?? { legs: 3, walk() { return "tri"; } }; return w.legs + w.walk(); } return g(undefined);` | `3tri` | `Unsupported binary operator 'Plus' for operand type 'any | int32'` |
| `class Man { legs = 2; walk(): string { return "man"; } } function g(a: Man | undefined): string { const w = a ?? { legs: 3, walk() { return "tri"; } }; return String(w.legs * 2); } return g(undefined);` | `6` | `Operator '*' cannot be applied to types 'any | int32' and '2'` |
| `class Man { legs = 2; walk(): string { return "man"; } } function g(a: Man | undefined): string { const w = a ?? { legs: 3, walk() { return "tri"; } }; return w.walk() + w.legs; } return g(undefined);` | `tri3` | `Unsupported binary operator 'Plus' for operand type 'void'` |

El acceso a un miembro de una unión de un interfaz y una clase tipa como `any` los campos de clase sin anotar (`kind = "sq"`); la absorción del interfaz lo oculta y pierde la clase.

## RT-147

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `interface Rw { a: number } const rw: Rw = { a: 4294967296 }; const c = Math.random() > 2; const w = c ? { a: 1, b: 2 } : rw; if ("b" in w) { return "has" + w.b; } return "no" + w.a;` | `no4294967296` | `No member 'b' on type 'Rw'` |

## RT-152

| Cuerpo de `main` | Node | Motor |
| --- | --- | --- |
| `function mk(a?: number, b = a ?? 5): number { return b + 1; } return String(mk());` | `6` | `undefined` |
