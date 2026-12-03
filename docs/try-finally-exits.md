# RT-73: `return`, `break` y `continue` fuera de `try`/`catch` ejecutan el `finally`

Sin opcodes nuevos ni cambio de versión de imagen: solo se usan `EnterTry`, `LeaveTry`, `StoreLocal`, `LoadLocal`, `LoadConst`, `CmpEq_I32`, `Branch*` y `Throw`. El verificador no cambia.

## Qué fallaba

En funciones que no son generadores, `GenerateTry` solo emitía el `finally` en la caída normal y en la ruta de excepción; `return`, `break` y `continue` eran un `Return` o un salto sin saber que salían de un `try`:

- `try { return 1 } finally { n += 10 }` no ejecutaba el `finally` (también con `break`/`continue`, simples o con etiqueta, desde el cuerpo del `try` y desde el `catch`; en `for`, `while`, `do`, `for...of`, `for...in`, `switch` y bloques con etiqueta);
- `break`/`continue` desde un `try` dejaban el manejador instalado en el marco: un `throw` posterior lo captura el `catch` equivocado y, en un bucle, la pila de manejadores crecía una entrada por vuelta;
- `finally { return | break | continue }` no podía sustituir una finalización pendiente;
- un `throw` dentro del `catch` de un `try/catch/finally` saltaba el `finally` (el manejador ya se había quitado), y un `finally` con `return` posterior nunca se alcanzaba;
- `finally { break }` / `finally { continue }` / un `return` en una copia de manejador de `try/finally` hacían fallar la verificación (`TS4001`, `incompatible member-reference stack join`) en funciones con una llamada a miembro, porque la copia del `finally` de la ruta de excepción se ejecutaba con la excepción aún en la pila de operandos.

Los generadores síncronos no lo sufrían (regiones `GEnter`/`GTransfer`) y no se tocan. Las funciones `async` no usan regiones: son un marco normal que se suspende en `Await`, así que reciben la misma transformación (con `await` dentro de `try`, `catch` y `finally`).

## Forma emitida

El generador mantiene por función la pila de `try` en curso (`TryExitContext`) y la profundidad de `try` de cada destino de `break`/`continue` (`TargetTryDepth`: bucles, `switch`, bloques con etiqueta). `return`, `break` y `continue` pasan por `EmitExit`:

- cuenta los manejadores todavía instalados entre la salida y su destino (cuerpo de `try`: 1, más 1 si es `try/catch/finally`; bloque `catch`: 1 solo en `try/catch/finally`, el del `finally`) y emite un `LeaveTry` por cada uno; sin `finally` en el camino `break`/`continue` quedan en un salto y `return` en el `Return` de siempre;
- en el primer `try` con `finally` guarda el valor de retorno (antes de ejecutar el `finally`), el identificador de la salida en el registro de finalización y salta al `finally`.

Un `try` con `finally` y una salida en su cuerpo o `catch`, y todo `try/catch/finally`, usa un **registro de finalización**: dos temporales (`tipo`, `valor`). El `finally` se emite una sola vez. Camino normal: `tipo = 0`; manejador de excepción: `valor = excepción`, `tipo = 1`; cada salida: `tipo = 2 + n`. Al final del `finally` un despacho corto reanuda la finalización: `tipo == 1` relanza `valor`; `tipo == 2 + n` repite la salida (cargando `valor` si es un `return`) **un nivel de `try` más afuera**, de modo que varios `finally` encadenados se ejecutan de dentro hacia fuera y una etiqueta que cruza varios `try` los atraviesa todos. El cuerpo del `finally` se genera con su `try` ya sacado de la pila: su propio `return`/`break`/`continue` va hacia los `try` exteriores y sustituye la finalización pendiente; un `throw` suyo la reemplaza.

Un `try/catch/finally` instala además un segundo manejador (`EnterTry` del `finally` antes del del `catch`) que cubre el bloque `catch`: una excepción lanzada ahí guarda `valor`/`tipo = 1` y va al `finally`.

Un `try/finally` sin `catch` y sin salida en su cuerpo conserva la disposición anterior (dos copias del `finally`, en caída normal y en la ruta de excepción), byte a byte; cuando el `finally` puede saltar fuera de sí mismo (`return`, o `break`/`continue` cuyo destino está fuera) la copia de la ruta de excepción guarda la excepción en un temporal (`StoreLocal` antes, `LoadLocal; Throw` después) en lugar de dejarla en la pila.

## Tamaño y bytecode

- Sin `try`, con `try/catch` (incluidos `return` dentro del `try` o del `catch`, también en métodos `async`), `try/finally` sin salidas y generadores: **bytecode idéntico** (GC 570: 25 módulos idénticos). `TryBytecodeShapeTests` fija las huellas.
- `try/catch/finally` **sin ninguna salida** también cambia (segundo manejador): 96 a 170 bytes (+74). Es el único cambio en código sin salidas y va en su propio commit para poder revertirse. Coste en ejecución: en un bucle cerrado de un millón de iteraciones, un `try/catch/finally` sin salidas pasó de unos 1750 ms a unos 2400 ms (alrededor de +35 %), por el par de manejadores y el registro de finalización; el resto de los bucles con `try` queda dentro del ruido.
- Un `try/finally` con un `return`: 96 a 167 bytes (+71); seis salidas distintas en un `try/finally`: unos +195; ocho `try/finally` anidados con `return`/`continue`/`break`: 523 a 1161 bytes (alrededor de +122%, lineal en la profundidad, el `finally` se emite una vez). Dos temporales por `try` con registro de finalización; las funciones sin ellos no cambian de marco.
- Visible para el anfitrión: solo comportamiento (el `finally` ahora se ejecuta, el manejador ya no se filtra, un `throw` en `catch` ejecuta el `finally`) y, para scripts con esos patrones, bytecode (y hash de contenido) distinto al recompilar.

## Límites

- Los generadores siguen con su mecanismo de regiones (`for (x of generador)` y `it.return()` con `yield` en `finally` siguen sin soporte, como antes); los generadores asíncronos y `for await` no se parsean en esta versión, así que no hay prueba de ellos.
- Las funciones o clases declaradas dentro de un `try` tienen su propia pila: un `return` dentro de una flecha no cruza el `try` exterior.

## Pruebas

`FinallyJumpHandlerCopyTests` (verificación de las copias del manejador), `TryExitStaleHandlerTests` (manejador obsoleto, 100 000 vueltas), `TryFinallyCompletionTests` y `TryFinallyCompletionProbeTests` (valores comprobados contra node), `CatchProtectedByFinally*Tests` y `TryBytecodeShapeTests` (identidad y tamaño). Habilita RT-52 (`for...of` perezoso): su envoltura `try { ... } finally { cerrar }` ya es correcta con `return` y `break`/`continue` con etiqueta.
