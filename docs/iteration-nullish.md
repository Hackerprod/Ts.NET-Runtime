# RT-61: iteración de null, undefined y no iterables; `in` sobre primitivos

Cambio visible para los programas TypeScript y para el anfitrión. Es solo de ejecución: el formato de bytecode y el bytecode generado no cambian.

## Qué cambia

Spread en arreglo (`[...x]`), spread en llamada (`f(...x)`), `for (const y of x)` y el resto de un arreglo (`const [a, ...r] = x`) con `x` igual a `null`, `undefined`, un número, un booleano, un bigint o un objeto simple (`{}`) lanzan un `TypeError` de script capturable por `try/catch`, con `ThrowOnNullishMemberRead` activado o desactivado (la lectura laxa de miembros no relaja un error que JS siempre lanza). Antes era una `InvalidOperationException` del anfitrión que el script no podía capturar.

| Fuente | Mensaje |
|---|---|
| `null` | `null is not iterable` |
| `undefined` | `undefined is not iterable (cannot read property Symbol(Symbol.iterator))` |
| `5`, `2.5`, `true` | `number 5 is not iterable (cannot read property Symbol(Symbol.iterator))`, `boolean true is not ...` |
| `10n` | `bigint 10 is not iterable (cannot read property Symbol(Symbol.iterator))` |
| `{}`, `{ a: 1 }` | `object is not iterable (cannot read property Symbol(Symbol.iterator))` |

Los textos reutilizan los de `NotIterableError` (RT-55 etapa 3). Diferencia con V8: V8 imprime el texto fuente (`x is not iterable`, `Spread syntax requires ...iterable[Symbol.iterator] to be a function`) y el ejecutor no lo tiene en tiempo de ejecución; los tests fijan `name == "TypeError"` y `is not iterable`.

Se itera como en JS, en spread y resto: cadenas (por punto de código: `"a😀b"` da 3 elementos), `Set`, `Map` (pares), `Uint8Array`, arreglos y **generadores**. El resto de una cadena, `Set` o `Map` antes era un error del anfitrión (`Array rest binding requires an array value`). `Array.from(generador)` también funciona (antes: error del anfitrión).

`"x" in v` con `v` igual a `null`, `undefined`, número, booleano, bigint o cadena lanza `TypeError: Cannot use 'in' operator to search for 'x' in <valor>` (antes devolvía `true` o `false`). Los receptores objeto (objetos, arreglos, `Map`, `Set`, funciones, cajas `String`) no cambian.

## Cambios visibles para el anfitrión

- Un spread, `for...of` o resto no iterable sin capturar llega como `TypeSharpScriptException` con `ScriptClassName == "TypeError"` en lugar de `InvalidOperationException`. `TypeSharpScriptException` hereda de `InvalidOperationException`, de modo que los `catch (InvalidOperationException)` existentes siguen funcionando; solo cambia el texto. En el GC (`GameCoordinatorScriptPlugin`) el único `catch` de ese tipo se filtra por el mensaje `Function 'tick' not found`.
- `"x" in <primitivo o nulo>` lanza en lugar de devolver un valor.
- Se ejecuta un generador en spread, resto y `Array.from` (capacidad nueva).

## `for...of` sobre un generador: perezoso desde RT-52

`for (const v of gen())` ya no lanza el `TypeError` de RT-61 ("for...of over a generator is not supported yet"): desde RT-52 itera de forma perezosa con el protocolo `next()`/`return()` y ejecuta el `finally` del generador al salir con `break`, `return`, `continue` con etiqueta o `throw`. Ver [`lazy-for-of.md`](lazy-for-of.md) (reglas, límites e imagen v23). Esa prueba de laziness es la misma razón por la que no se vació el generador antes: eso habría dado `abc[1][2]` en vez de `a[1]b[2]c`. Un generador pasado por un molde a una fuente tipada (`as unknown as number[]`) sigue lanzando el error de RT-61. Spread, resto y `Array.from` consumen todo, de modo que vaciar es correcto.

Un generador infinito en spread, resto o `Array.from` se detiene en los límites de instrucciones y memoria (`Execution limit exceeded`, no capturable), como el constructor de `Set`. Con `Array.from(gen, f)` el generador se vacía antes de llamar a `f` (JS intercala ambos).

## Límites conocidos

- Desestructuración sin resto de un iterable que no es arreglo: `const [a, b] = new Set([1, 2])` o `= gen()` da `undefined` en los elementos simples porque son lecturas por índice, mientras que el elemento resto sí itera (`[x, ...r]` da `r` correcto). Con una cadena funciona. Fijado en `IterationNullishTests.NonRestDestructuringOfASetOrGeneratorReadsUndefinedKnownLimit`; corrección prevista en RT-65 (lowering por `IterableValues`, con cuidado para generadores infinitos).
- `const [a, ...r] = null` con un elemento previo falla antes con `Cannot read properties of null (reading '0')` (u otro texto según el modo) en vez de `null is not iterable`; sigue siendo `TypeError`. Con solo resto (`const [...r] = null`) el texto es el de arriba.
- Spread en `new`: `new P(...x)` con `x` igual a `null` no lanza (igual que antes); no pasa por el mismo punto que el spread en arreglo y llamada.
- `a.push(...iterable)`, `splice(i, n, ...iterable)` y `unshift(...iterable)` sobre un arreglo fallan con un error del anfitrión (`Receiver is not an array`) para cualquier iterable, también antes de RT-61; `Math.max(...)`, `String.fromCharCode(...)` y las funciones del script sí funcionan. Propuesto como ticket RT-66.
- `[...generadorAsync()]` lanza `TypeError: object is not iterable (cannot read property Symbol(Symbol.iterator))`; un generador async no es iterable de forma síncrona, el texto es el genérico.
- Un objeto con `length` (`{ length: 2 }`) sigue aceptándose en spread (JS lo rechaza); se conserva por compatibilidad.
- `new Set(5)` sigue siendo `TypeError: Set constructor requires an iterable`; `new Set(null)`, `new Map(null)` son vacíos; `Array.from(null | undefined)` es `TypeError`; `Array.from(5)` y `Array.from(true)` dan `[]` (todo como en JS y fijado en las pruebas).
- `for (const c of "ab")` con una cadena de tipo literal y `yield*` siguen sin soportarse; la clave dinámica `k in o` sigue siendo el error de compilación TS4001 para receptores no literales.

Pruebas: `IterationNullishTests` (TypeSharp.Tests) y `ArrayRestOfAnIterableNonArraySource_*`, `ArrayRestOfANonIterable_*`, `InOperatorOnNullishOrPrimitive_*` (VM.Tests). Tres pruebas previas fijaban el comportamiento incorrecto y se cambiaron: `ArrayRestOfANonArraySource_IsStillAHostError_InBothModes` (3 casos: cadena, Set, Map; solo registraban la falta de soporte) pasa a comprobar la iteración, e `InOperatorRetainsNonObjectFallback("unrecognized", null)` (afirmaba `true` para `in null`) pasa a esperar `TypeError`.
