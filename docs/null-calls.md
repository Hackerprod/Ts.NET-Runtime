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
- `f()` con `f` nulo: `InvalidOperationException("Value 'null' is not callable")`. (Si `f` es un `let` con flecha aún sin inicializar, ahora es un `ReferenceError`: ver [`tdz-let-arrows.md`](tdz-let-arrows.md).)
- `delete` sobre `null`/`undefined`: no-op que devolvía `true`/`false` sin error.

## Sin cambios

- Lecturas de miembros de `null`/`undefined` (`n.x`, `n["x"]` sobre `undefined`): ahora lanzan `TypeError` (etapa 3, opción `ThrowOnNullishMemberRead`, ver [`null-reads.md`](null-reads.md)). La llamada `o.m()` lanza en ambos modos porque es una llamada, no por la lectura.
- Llamadas opcionales (`o?.m()`, `o.m?.()`, `o?.a.b.c()`) siguen en silencio y devuelven `undefined`.
- Llamadas y `delete` sobre receptores válidos, métodos de objetos del anfitrión, etiquetas de método separadas (`TypedDotTag`), y los callbacks nativos con callee nulo (`Array.from(x, null)`, `sort(null)`, `reduce`): conservan sus mensajes y tipos de excepción actuales (`Value 'null' is not callable` desde dentro de un builtin).
- Desestructurar una fuente nula: etapa 3, ver [`null-reads.md`](null-reads.md).

## Receptores tipados (etapa 3)

Una llamada de instancia tipada se compila como llamada directa (`C::m`, `Array::map`, `String::...`) sin pasar por el despacho dinámico. Desde la etapa 3 esas llamadas, y los getters tipados, llevan una guardia de receptor bajo la opción `ThrowOnNullishMemberRead` (activada por defecto): `c!.m()`, `a!.map(f)`, `s!.toUpperCase()`, `m!.get(k)`, `d!.getTime()` y `c!.p` con el receptor nulo lanzan `TypeError: Cannot read properties of null (reading 'm')`, antes de evaluar los argumentos. Ver [`null-reads.md`](null-reads.md). Con la opción desactivada conservan el comportamiento anterior: el método de clase se ejecuta con `this` nulo y `a!.map(f)` lanza `InvalidOperationException` del anfitrión ("'Array::map' requires an array receiver, got null").

El texto de "no es una función" nunca muestra nombres de tipos CLR: objeto `[object Object]`, arreglo `[object Array]`, cadena entre comillas.

No hay opción de configuración ni variable de entorno en esta etapa: el cambio es incondicional.
