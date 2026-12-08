# `for...of` perezoso sobre generadores

## Comportamiento

`for (const v of fuente)` con una fuente de tipo `any` (una llamada a un generador es `any`) o anotada `Generator<T>`, `Iterable<T>`, `IterableIterator<T>` o `Iterator<T>` usa el protocolo `next()`/`return()` sin vaciar la fuente.

```
{ const $it = IterOp(open, fuente);
  try { for (; IterOp(step, $it); ) { <decl> x = IterOp(value, $it); cuerpo } }
  finally { IterOp(close, $it); } }
```

- El generador avanza una vuelta cada vez: los efectos se intercalan como en JS, el cuerpo no corre si el generador lanza antes del primer `yield`, y un generador infinito con `break` termina.
- `close` llama a `return()` una sola vez, si el generador no está terminado ni en ejecución, en `break`, `continue` con etiqueta, `break` con etiqueta, `return` y `throw` del cuerpo. Un generador que lanzó desde `next()` ya está terminado y no se vuelve a cerrar. Se apoya en el registro de finalización de [`try-finally-exits.md`](try-finally-exits.md), también en funciones `async` (con `await` en el cuerpo) y dentro de generadores (regiones).
- El valor de retorno del generador se ignora; el bucle con etiqueta (`outer: for (const a of gen())`) acepta `continue outer`/`break outer`.
- Cada vuelta liga una variable nueva (`let`/`const`); la cabecera admite desestructuración (`const [k, v] of gen()`), y una cabecera que lanza (elemento `null`) cierra el generador una vez.
- Las fuentes `any` que no son generadores (arreglos, `Map`, `Set`, cadenas, `Uint8Array` guardados en `any`) se envuelven en un generador interno y se iteran con el mismo cursor. `null`, `undefined`, números, booleanos y `{}` dan el `TypeError` de [`iteration-nullish.md`](iteration-nullish.md).
- La variable del bucle de un `for...of` perezoso es `any`.

Las demás fuentes (arreglos y tuplas tipados, cadenas, `Map`, `Set`, `Uint8Array`, `Object.entries`, literales de arreglo, interfaces) se bajan a una instantánea (`IterableValues`) sin cambio de bytecode ni de versión de imagen.

## Límites

- Los arreglos, `Map`, `Set` y cadenas guardados en `any`, y todo arreglo tipado (también `any[]`, que se puede iterar desde RT-75), se iteran como instantáneas: no se observa lo que el cuerpo les añada (`[1, 2, 3]` con `push(4)` dentro hace 3 vueltas; JS hace 4; `for (const x of a) { if (n < 3) a.push(x); n++; }` con `a: any[] = [1, 2]` da `24` y node `55`).
- Un tipo del usuario llamado `Generator`, `Iterable`, `IterableIterator` o `Iterator` (clase o interfaz) también toma la ruta perezosa (la regla es por nombre): un objeto no iterable da el `TypeError` de no iterable en `open`.
- Un generador pasado por un molde a una fuente tipada (`g() as unknown as number[]`) lanza `for...of over a generator is not supported yet; ...` desde `IterableValues`.
- Si el cuerpo lanza y además el `finally` del generador lanza al cerrarse, esta VM informa del error de `return()` y JS conserva el del cuerpo. Con `break`/`return` y un `finally` que lanza, el resultado coincide con JS.
- Los recorridos recursivos con `for (const x of walk(hijo))` pasan por la re-entrada nativa y se limitan como cualquier recursión: `RangeError` capturable ([`call-depth.md`](call-depth.md)).
- Un `for...of` perezoso gasta presupuesto de instrucciones más despacio que la bajada a instantánea; un generador infinito con `break` termina; `outer: for (a of cnt(200000)) for (b of cnt(2)) continue outer` supera un `MaximumInstructions` de 10 millones si el anfitrión lo fija (no hay límite por defecto), error no capturable.
- No se soportan iterables del usuario (`[Symbol.iterator]`; el dialecto no tiene `Symbol` ni claves calculadas en clases), `yield*`, `for await` ni `*método()` en clases.
- `for (const v of a)` con una cadena literal (`for (const c of 'abc')`) o una tupla es un error de compilación (`for...of requires an iterable value, got '[number, string]'`). `Float32Array` y `Float64Array` no existen en ejecución y `new` sobre ellos es un error de compilación (`Uint8Array` sí es iterable).
- `str + any + str + any(undefined)` devuelve `0` y `30 + undefined` devuelve `30` (reproducible con `it.next()` sin `for...of`).

## Imagen de bytecode v23

Un opcode, `IterOp` (0xDF, operando Int32 0..3: abrir, avanzar, valor, cerrar), de ancho fijo y sin sección propia.

- Versión 23 (`IterVersion`), escrita solo si hay un `IterOp` (`header 23, 2`; `23, 22, 2` si también hay una llamada `Tdz::`, ver [`tdz-let-arrows.md`](tdz-let-arrows.md)). Las imágenes v22 y anteriores se cargan sin cambio. Una v23 sin `IterOp`, o un `IterOp` sin v23, se rechaza (`Iteration instructions require bytecode version 23`).
- Una VM anterior rechaza una v23 al cargar (`Unsupported bytecode version`). Un anfitrión que guarda imágenes compiladas y las carga con una VM más vieja debe recompilar o fijar el mismo `TypeSharp.VM` para compilar y cargar.
- Una imagen v2/v3 compilada antes de esta función contiene `IterableValues` y conserva el `TypeError` hasta recompilar.
- El disparador más común de la v23 es un `for...of` sobre un arreglo o `Map` guardado en `any`, no solo un generador. Los programas con bucles solo tipados conservan versión, bytes y hash de contenido.
- Verificador: `IterOp` con la pila vacía es `BytecodeVerificationException` en la carga; operando fuera de 0..3, `invalid iteration operation`; un cursor que no es un generador en los pasos 1..3 es un `TypeError` de script (`for...of iteration cursor expected`).

## Para el anfitrión

1. `for (x of <generador>)` corre de forma perezosa; un script que capturaba el `TypeError` anterior cambia de comportamiento.
2. Un script con un `for...of` sobre `any` o sobre un tipo `Generator`/`Iterable`/... genera una imagen v23 y su hash de contenido cambia al recompilar.
3. Cada vuelta asigna el objeto resultado (como un `next()` manual) y los arreglos `any` usan un envoltorio por bucle.
