# RT-55 etapa 2: llamadas y `delete` sobre `null` y `undefined`

Cambios visibles para el código anfitrión y para los programas TypeScript. Pruebas: `NullishCallTests`, `VMTests.NullCall_ThrowsCatchableTypeError`.

## Comportamiento

Estas operaciones lanzan un `TypeError` de script, como en JavaScript, en lugar de una `InvalidOperationException` del anfitrión (que ningún `try/catch` del script podía atrapar) o de un no-op silencioso:

| Código | Mensaje |
|---|---|
| `o.m()` con `o` `null`/`undefined` (también `a[5].m()`, `f().m()`, `o.ausente.m()`) | `Cannot read properties of undefined (reading 'm')` / `... of null ...` |
| `delete o.x`, `delete o[k]` con `o` `null`/`undefined` | `Cannot convert undefined or null to object` |
| `o.n()` con `n` un número u otro valor no invocable, o ausente | `n is not a function` |
| `f()` con `f` `null`, `undefined` o un valor no invocable (variable `any`) | `null is not a function`, `undefined is not a function`, `3 is not a function` |

El error es un `TypeError` normal: `try/catch` lo atrapa, `e instanceof TypeError` es verdadero, `e.name`/`e.message` llevan el texto. Si nadie lo atrapa, el anfitrión recibe `TypeSharpScriptException` con `ScriptClassName == "TypeError"`.

Diferencia con V8: el tiempo de ejecución no conserva el texto fuente de la expresión, así que "no es una función" nombra el selector (`n`) o el valor (`undefined`), no `o.n` ni `f`.

## Antes

- `o.m()` sobre `null`/`undefined`: `InvalidOperationException("Function 'm' not found for receiver null argCount=1")`.
- `o.n()` sobre un miembro ausente o no invocable: `InvalidOperationException("Function 'n' not found for receiver object:Object ...")`.
- `f()` con `f` nulo: `InvalidOperationException("Value 'null' is not callable")`.
- `delete` sobre `null`/`undefined`: no-op que devolvía `true`/`false` sin error.

## Sin cambios

- Lecturas de miembros de `null`/`undefined` (`n.x`, `n["x"]` sobre `undefined`): ahora lanzan `TypeError` (etapa 3, opción `ThrowOnNullishMemberRead`, ver [`null-reads.md`](null-reads.md)). La llamada `o.m()` lanza en ambos modos porque es una llamada, no por la lectura.
- Llamadas opcionales (`o?.m()`, `o.m?.()`, `o?.a.b.c()`) siguen en silencio y devuelven `undefined`.
- Llamadas y `delete` sobre receptores válidos, métodos de objetos del anfitrión, etiquetas de método separadas (`TypedDotTag`), y los callbacks nativos con callee nulo (`Array.from(x, null)`, `sort(null)`, `reduce`): conservan sus mensajes y tipos de excepción actuales (`Value 'null' is not callable` desde dentro de un builtin).
- Desestructurar una fuente nula: etapa 3, ver [`null-reads.md`](null-reads.md).

## Límites conocidos (etapa 3)

Receptores tipados con valor nulo siguen fuera de esta etapa, porque no pasan por el despacho dinámico:

- Métodos de clase: `const c: C | null = null; c!.m()` y `this.m()` dentro de un método separado de su objeto se compilan como llamada directa a `C::m` y ejecutan el método con `this` nulo.
- Métodos de tipos nativos con receptor tipado nulo: `a!.map(f)` sobre un arreglo nulo sigue lanzando `InvalidOperationException` del anfitrión ("'Array::map' requires an array receiver, got null"); `s!.toUpperCase()`, `m!.get(k)` y `d!.getTime()` sobre `String`, `Map` o `Date` nulos lanzan errores capturables pero con texto propio ("String method requires a String receiver", "Receiver is not a Map/Date"), no `TypeError` de V8. `a!.length` sobre un arreglo nulo devuelve `null` (lectura).

Cubrirlos exige una guardia de receptor en el IR (solo para receptores estáticamente anulables o con `!`) y va junto con la política de lecturas de la etapa 3, bajo su opción.

El texto de "no es una función" nunca muestra nombres de tipos CLR: objeto `[object Object]`, arreglo `[object Array]`, cadena entre comillas.

No hay opción de configuración ni variable de entorno en esta etapa: el cambio es incondicional.
