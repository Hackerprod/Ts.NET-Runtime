# RT-52: `for...of` perezoso sobre generadores

Cambio visible para los programas TypeScript y para el anfitrión. Sustituye al `TypeError` de RT-61 para `for (const v of gen())`.

## Qué cambia

`for (const v of fuente)` con una fuente de tipo `any` (una llamada a un generador es `any`) o anotada `Generator<T>`, `Iterable<T>`, `IterableIterator<T>` o `Iterator<T>` ya no vacía ni rechaza la fuente: usa el protocolo `next()`/`return()`.

```
{ const $it = IterOp(open, fuente);
  try { for (; IterOp(step, $it); ) { <decl> x = IterOp(value, $it); cuerpo } }
  finally { IterOp(close, $it); } }
```

- El generador avanza una vuelta cada vez: los efectos se intercalan como en JS (`[1][2][3]a.b.c.F`, no `abc[1][2][3]`), el cuerpo no corre si el generador lanza antes del primer `yield`, y un generador infinito con `break` termina.
- `close` llama a `return()` una sola vez, si el generador no está terminado ni en ejecución, en `break`, `continue` con etiqueta, `break` con etiqueta, `return` y `throw` del cuerpo. Un generador que lanzó desde `next()` ya está terminado y no se vuelve a cerrar (como en JS). Se apoya en el registro de finalización de RT-73 (`try { bucle } finally { close }`), también en funciones `async` (con `await` en el cuerpo) y dentro de generadores (regiones).
- El valor de retorno del generador se ignora; el bucle con etiqueta (`outer: for (const a of gen())`) acepta `continue outer`/`break outer`.
- Cada vuelta liga una variable nueva (`let`/`const`), como en RT-48/49/50; la cabecera admite desestructuración (`const [k, v] of gen()`), y una cabecera que lanza (elemento `null`) cierra el generador una vez.
- Fuentes `any` que no son generadores (arreglos, `Map`, `Set`, cadenas, `Uint8Array` guardados en `any`) se envuelven en un generador interno y se iteran con el mismo cursor: resultado idéntico al de antes. `null`, `undefined`, números, booleanos y `{}` siguen dando el `TypeError` de RT-61 con los mismos textos ([`iteration-nullish.md`](iteration-nullish.md)).
- La variable del bucle de un `for...of` perezoso es `any` (para fuentes `any` ya lo era).

Las demás fuentes (arreglos y tuplas tipados, cadenas, `Map`, `Set`, `Uint8Array`, `Object.entries`, literales de arreglo, interfaces) conservan la bajada a instantánea (`IterableValues`): su bytecode es idéntico byte a byte y no cambia de versión de imagen.

## Reglas por tipo y límites

- **Arreglos, `Map`, `Set` y cadenas guardados en `any` son instantáneas**: no se observa lo que el cuerpo les añada (`[1, 2, 3]` con `push(4)` dentro hace 3 vueltas; JS hace 4). Igual que antes de RT-52.
- **Un tipo del usuario llamado `Generator`, `Iterable`, `IterableIterator` o `Iterator`** (clase o interfaz) también toma la ruta perezosa (la regla es por nombre): un objeto no iterable da el mismo `TypeError` de RT-61 en `open`.
- **Un generador pasado por un molde a una fuente tipada** (`g() as unknown as number[]`) sigue lanzando el error de RT-61 desde `IterableValues` (`for...of over a generator is not supported yet; ...`): es lo único que queda en ese camino.
- **D-52-4 (desviación fijada)**: si el cuerpo lanza y además el `finally` del generador lanza al cerrarse, esta VM informa del error de `return()` (`fin`) y JS conserva el del cuerpo (`body`). Corregirlo exigiría un `catch` por bucle (unos 74 bytes y un segundo par de manejadores en cada bucle). Con `break`/`return` y un `finally` que lanza, el resultado coincide con JS. Fijado en `ThrowFromReturnReplacesTheBodyExceptionKnownDeviation`.
- **Profundidad**: la VM no tiene guarda de profundidad de llamadas; una recursión profunda mata el proceso anfitrión (unos 35 niveles en Debug, unos 150 en Release en el hilo del arnés de pruebas). Los recorridos recursivos de árboles con `for (const x of walk(hijo))` son alcanzables desde RT-52 y tienen el mismo límite que cualquier recursión (también una cadena manual de `it.next()` en la base). Ticket aparte: RT-76.
- Presupuesto de instrucciones: el bucle perezoso sobre un arreglo `any` consume el presupuesto más despacio que antes (construir y recorrer 200 000 elementos llegaba a `Execution limit exceeded` en la base y ahora pasa); un generador infinito con `break` termina. `outer: for (a of cnt(200000)) for (b of cnt(2)) continue outer` agota el presupuesto por defecto (10 millones), no es capturable.
- Fuera de alcance: iterables del usuario (`[Symbol.iterator]`; el dialecto no tiene `Symbol` ni claves calculadas en clases), `yield*`, `for await`, `*método()` en clases.

### Límites previos que se ven al probar (no son RT-52)

- `for (const v of a)` con `a: any[]`, una cadena literal (`for (const c of 'abc')`) o una tupla es un error de compilación (`for...of requires an iterable value, got 'any[]'`): la comprobación toma el arreglo de `any` por no iterable. Ticket RT-75.
- `Float32Array` y `Float64Array` no son iterables en ejecución (`Uint8Array` sí). Ticket RT-75.
- `str + any + str + any(undefined)` devuelve `0` y `30 + undefined` devuelve `30` (reproducible en la base con `it.next()` sin `for...of`). Ticket RT-77.
- No hay guarda de profundidad de llamadas: RT-76.

## Imagen de bytecode v23

Un opcode nuevo, `IterOp` (0xDF, operando Int32 0..3: abrir, avanzar, valor, cerrar), de ancho fijo y sin sección propia (el patrón de v21 `CheckReceiver` y v22 `Tdz::`).

- Versión 23 (`IterVersion`), sobre más externo, escrita solo si hay un `IterOp` (`header 23, 2`; `23, 22, 2` si también hay una llamada `Tdz::`). Las imágenes v22 y anteriores se cargan sin cambio. Lectura simétrica: una v23 sin `IterOp`, o un `IterOp` sin v23, se rechaza (`Iteration instructions require bytecode version 23`).
- **Una VM anterior rechaza una v23 al cargar** (`Unsupported bytecode version`, por versión, antes de mirar los opcodes). Un anfitrión que guarda imágenes compiladas y las carga con una VM más vieja debe recompilar o fijar el mismo `TypeSharp.VM` para compilar y cargar.
- **Imágenes cacheadas antes del cambio**: una imagen v2/v3 de un `for...of` sobre un generador sigue conteniendo `IterableValues` y por tanto sigue lanzando el `TypeError` de RT-61 hasta que se recompile; solo una compilación nueva produce `IterOp`.
- El disparador más común de la v23 es un `for...of` sobre un arreglo o `Map` guardado en `any`, no solo un generador. Los programas con bucles solo tipados conservan versión, bytes y hash de contenido (`GC/570`: 25 módulos con hashes idénticos; su único `for...of`, `Profile.ts`, es tipado).
- Verificador: `IterOp` con la pila vacía es `BytecodeVerificationException` en la carga; operando fuera de 0..3, `invalid iteration operation`; un cursor que no es un generador en los pasos 1..3 es un `TypeError` de script (`for...of iteration cursor expected`), no `InvalidCastException`.

## Cambios visibles para el anfitrión

1. `for (x of <generador>)` ya no lanza: corre de forma perezosa. Un script que capturaba el `TypeError` de RT-61 cambia de comportamiento; los textos de error de fuentes nulas o no iterables son los mismos.
2. Imagen v23 para scripts con un `for...of` sobre `any` o sobre un tipo `Generator`/`Iterable`/... (apartado anterior).
3. El bytecode y el hash de contenido de un script con un `for...of` sobre `any` cambian al recompilar (5 bytes en el bucle mínimo del corpus).
4. Una asignación nueva por vuelta (el objeto resultado, como un `next()` manual) para generadores y un envoltorio por bucle para arreglos `any`; rendimiento de los bucles `any` igual o algo mejor, el generador perezoso cuesta lo mismo que un bucle manual con `next()`.

## Pruebas

`IterImageTests` (imágenes armadas a mano: ida y vuelta, sobres, rangos, pila vacía, cursor inválido), `LazyForOfShapeTests` (las formas tipadas siguen con `IterableValues`, sin `IterOp`, con el hash de sus instrucciones tomado en `baf4a23`; las formas perezosas son v23 con `IterOp` y sin `IterableValues`), `LazyForOfTests` (una fila por comportamiento con valores de node, la matriz de salidas contexto x profundidad 1..4 x salida generada por `MatrixSource` y las pruebas de D-52-4, módulo cruzado y tipo `Generator` del usuario) y `IterationNullishTests.ForOfOverAGeneratorRunsLazilyAndReturnsFromTheBody` (antes fijaba el `TypeError`).
