# `return`, `break` y `continue` fuera de `try`/`catch` ejecutan el `finally`

Sin opcodes nuevos ni cambio de versión de imagen: solo se usan `EnterTry`, `LeaveTry`, `StoreLocal`, `LoadLocal`, `LoadConst`, `CmpEq_I32`, `Branch*` y `Throw`. El verificador no cambia.

## Comportamiento

En funciones que no son generadores:

- `return`, `break` y `continue` (simples y con etiqueta) que salen de un `try` o `catch` ejecutan el `finally` (`try { return 1 } finally { n += 10 }` da `1:10`), en `for`, `while`, `do`, `for...of`, `for...in`, `switch` y bloques con etiqueta;
- quitan el manejador: un `throw` posterior no lo captura el `catch` obsoleto y en un bucle la pila de manejadores no crece;
- un `finally` con `return`/`break`/`continue` sustituye la finalización pendiente, y un `throw` suyo la reemplaza;
- un `throw` dentro del `catch` de un `try/catch/finally` ejecuta el `finally`;
- `finally { break }` / `finally { continue }` compilan y verifican.

Los generadores síncronos usan regiones `GEnter`/`GTransfer` y no se tocan. Las funciones `async` no usan regiones (son un marco normal que se suspende en `Await`), así que reciben la misma transformación, también con `await` dentro de `try`, `catch` y `finally`.

## Forma emitida

El generador mantiene por función la pila de `try` en curso (`TryExitContext`) y la profundidad de `try` de cada destino de `break`/`continue` (`TargetTryDepth`: bucles, `switch`, bloques con etiqueta). `return`, `break` y `continue` pasan por `EmitExit`:

- cuenta los manejadores todavía instalados entre la salida y su destino (cuerpo de `try`: 1, más 1 si es `try/catch/finally`; bloque `catch`: 1 solo en `try/catch/finally`, el del `finally`) y emite un `LeaveTry` por cada uno; sin `finally` en el camino, `break`/`continue` quedan en un salto y `return` en el `Return` habitual;
- en el primer `try` con `finally` guarda el valor de retorno (antes de ejecutar el `finally`), el identificador de la salida en el registro de finalización y salta al `finally`.

Un `try` con `finally` y una salida en su cuerpo o `catch`, y todo `try/catch/finally`, usa un **registro de finalización**: dos temporales (`tipo`, `valor`). El `finally` se emite una sola vez. Camino normal: `tipo = 0`; manejador de excepción: `valor = excepción`, `tipo = 1`; cada salida: `tipo = 2 + n`. Al final del `finally` un despacho corto reanuda la finalización: `tipo == 1` relanza `valor`; `tipo == 2 + n` repite la salida (cargando `valor` si es un `return`) **un nivel de `try` más afuera**, de modo que varios `finally` encadenados se ejecutan de dentro hacia fuera y una etiqueta que cruza varios `try` los atraviesa todos. El cuerpo del `finally` se genera con su `try` ya sacado de la pila: su propio `return`/`break`/`continue` va hacia los `try` exteriores.

Un `try/catch/finally` instala además un segundo manejador (`EnterTry` del `finally` antes del del `catch`) que cubre el bloque `catch`: una excepción lanzada ahí guarda `valor`/`tipo = 1` y va al `finally`.

Un `try/finally` sin `catch` y sin salida en su cuerpo emite dos copias del `finally` (caída normal y ruta de excepción); cuando el `finally` puede saltar fuera de sí mismo, la copia de la ruta de excepción guarda la excepción en un temporal (`StoreLocal` antes, `LoadLocal; Throw` después) en lugar de dejarla en la pila.

## Bytecode

- Código sin `try`, `try/catch` (incluidos `return` dentro del `try` o del `catch`, también en métodos `async`), `try/finally` sin salidas y generadores: bytecode idéntico.
- Todo `try/catch/finally` cambia el bytecode (segundo manejador) y los `try/finally` con salidas crecen (el `finally` se emite una vez, así que el crecimiento es lineal en la profundidad de anidación). El segundo manejador y el registro de finalización tienen un coste de ejecución apreciable en bucles muy cortos con `try/catch/finally`.
- Los dos temporales del registro solo se reservan en los `try` que lo usan.
- Para el anfitrión, un script con estos patrones tiene bytecode (y hash de contenido) distinto al recompilar.

## Límites

- Los generadores conservan su mecanismo de regiones (`it.return()` con `yield` en `finally` no está soportado); los generadores asíncronos y `for await` no se parsean.
- Las funciones o clases declaradas dentro de un `try` tienen su propia pila: un `return` dentro de una flecha no cruza el `try` exterior.
- El `for...of` perezoso ([`lazy-for-of.md`](lazy-for-of.md)) se apoya en esta transformación para su envoltura `try { ... } finally { cerrar }`.
