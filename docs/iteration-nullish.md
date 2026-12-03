# Iteración de null, undefined y no iterables; `in` sobre primitivos

Es de ejecución; solo cambia el bytecode de los patrones de arreglo sobre `Set`, `Map` y cadenas con tipo estático (leen una copia por `IterableValues`) y el formato no cambia.

## Comportamiento

Spread en arreglo (`[...x]`), spread en llamada (`f(...x)`), `for (const y of x)` y el resto de un arreglo (`const [a, ...r] = x`) con `x` igual a `null`, `undefined`, un número, un booleano, un bigint o un objeto simple (`{}`) lanzan un `TypeError` de script capturable por `try/catch`, con `ThrowOnNullishMemberRead` activado o desactivado (la lectura laxa de miembros no relaja un error que JS siempre lanza).

| Fuente | Mensaje |
|---|---|
| `null` | `null is not iterable` |
| `undefined` | `undefined is not iterable (cannot read property Symbol(Symbol.iterator))` |
| `5`, `2.5`, `true` | `number 5 is not iterable (cannot read property Symbol(Symbol.iterator))`, `boolean true is not ...` |
| `10n` | `bigint 10 is not iterable (cannot read property Symbol(Symbol.iterator))` |
| `{}`, `{ a: 1 }` | `object is not iterable (cannot read property Symbol(Symbol.iterator))` |

Diferencia con V8: V8 imprime el texto fuente (`x is not iterable`) y el ejecutor no lo tiene en tiempo de ejecución.

Se itera como en JS, en spread y resto: cadenas (por punto de código: `"a😀b"` da 3 elementos), `Set`, `Map` (pares), `Uint8Array`, arreglos y **generadores**. `Array.from(generador)` también funciona.

Un patrón de arreglo (`const [a, b] = x`, `[a, b] = x`, patrones anidados y parámetros) sobre una fuente de tipo estático `Set`, `Map` o `string` (un literal incluido) lee los elementos en orden de iteración: `Set` en orden de inserción, `Map` como pares `[clave, valor]`, cadenas por punto de código. Los huecos (`[, b]`) avanzan una posición, el valor por defecto solo se aplica a `undefined` y el resto (`...r`) recoge lo que queda; si la fuente tiene menos elementos que el patrón, los sobrantes son `undefined`. La expresión `([a, b] = s)` vale `s`, no la copia. Arreglos, tuplas y `Uint8Array` se leen por índice como antes, byte a byte.

`"x" in v` con `v` igual a `null`, `undefined`, número, booleano, bigint o cadena lanza `TypeError: Cannot use 'in' operator to search for 'x' in <valor>`. Los receptores objeto (objetos, arreglos, `Map`, `Set`, funciones, cajas `String`) no cambian.

## Anfitrión

- Un spread, `for...of` o resto no iterable sin capturar llega como `TypeSharpScriptException` con `ScriptClassName == "TypeError"`, que hereda de `InvalidOperationException`: los `catch (InvalidOperationException)` siguen funcionando.
- Un generador se puede ejecutar en spread, resto y `Array.from`.

## `for...of` sobre un generador

`for (const v of gen())` itera de forma perezosa con `next()`/`return()` y ejecuta el `finally` del generador al salir con `break`, `return`, `continue` con etiqueta o `throw`: ver [`lazy-for-of.md`](lazy-for-of.md). Un generador pasado por un molde a una fuente tipada (`as unknown as number[]`) lanza el `TypeError` de la tabla. Spread, resto y `Array.from` consumen todo el generador; uno infinito se detiene en los límites de instrucciones y memoria (`Execution limit exceeded`, no capturable), como el constructor de `Set`. Con `Array.from(gen, f)` el generador se vacía antes de llamar a `f` (JS intercala ambos).

## Límites

- Desestructuración sin resto de una fuente `any` o de un generador: `const [a, b] = gen()` da `undefined` en los elementos simples (son lecturas por índice), mientras que el elemento resto sí itera (`[x, ...r]` da `r` correcto); lo mismo vale para un `Set`, un `Map` o una cadena de tipo `any`, una unión o un parámetro de callback sin tipo.
- Con una fuente `Set`, `Map` o cadena de tipo estático, los valores por defecto y los destinos del patrón se evalúan después de tomar todos los elementos, y `const [a] = s` copia toda la colección antes de leer.
- Una fuente `null` o `undefined` de tipo `Set`, `Map` o cadena lanza `TypeError` con el texto de la tabla (`null is not iterable`, `undefined is not iterable (...)`), también con `ThrowOnNullishMemberRead(false)` y con el patrón vacío `[]`.
- Un patrón de arreglo que es propiedad de un patrón de objeto (`const { x: [a, b] } = o`, también en parámetros) o que está anidado en la cabecera de `for...of` se lee por índice: con un `Set` da `undefined` y con una cadena da unidades UTF-16.
- `const [a, ...r] = null` con un elemento previo falla antes con `Cannot read properties of null (reading '0')` en vez de `null is not iterable`; sigue siendo `TypeError`. Con solo resto (`const [...r] = null`) el texto es el de la tabla.
- `new P(...x)` con `x` igual a `null` no lanza.
- `a.push(...iterable)`, `splice(i, n, ...iterable)` y `unshift(...iterable)` sobre un arreglo fallan con un error del anfitrión (`Receiver is not an array`) para cualquier iterable; `Math.max(...)`, `String.fromCharCode(...)` y las funciones del script sí funcionan.
- `[...generadorAsync()]` lanza `TypeError: object is not iterable (cannot read property Symbol(Symbol.iterator))`; un generador async no es iterable de forma síncrona.
- Un objeto con `length` (`{ length: 2 }`) se acepta en spread (JS lo rechaza).
- `new Set(5)` es `TypeError: Set constructor requires an iterable`; `new Set(null)` y `new Map(null)` son vacíos; `Array.from(null | undefined)` es `TypeError`; `Array.from(5)` y `Array.from(true)` dan `[]` (como en JS).
- `for (const c of "ab")` con una cadena de tipo literal y `yield*` no se soportan; la clave dinámica `k in o` es el error de compilación TS4001 para receptores no literales.
