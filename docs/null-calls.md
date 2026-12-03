# Llamadas y `delete` sobre `null` y `undefined`

Estas operaciones lanzan un `TypeError` de script, como en JavaScript, no una `InvalidOperationException` del anfitrión ni un no-op silencioso:

| Código | Mensaje |
|---|---|
| `o.m()` con `o` `null`/`undefined` (también `a[5].m()`, `f().m()`, `o.ausente.m()`) | `Cannot read properties of undefined (reading 'm')` / `... of null ...` |
| `delete o.x`, `delete o[k]` con `o` `null`/`undefined` | `Cannot convert undefined or null to object` |
| `o.n()` con `n` un número u otro valor no invocable, o ausente | `n is not a function` |
| `f()` con `f` `null`, `undefined` o un valor no invocable (variable `any`) | `null is not a function`, `undefined is not a function`, `3 is not a function` |

El error es un `TypeError` normal: `try/catch` lo atrapa, `e instanceof TypeError` es verdadero, `e.name`/`e.message` llevan el texto. Si nadie lo atrapa, el anfitrión recibe `TypeSharpScriptException` con `ScriptClassName == "TypeError"`. Un `let` con flecha aún sin inicializar lanza `ReferenceError` ([`tdz-let-arrows.md`](tdz-let-arrows.md)).

Límite: el runtime no conserva el texto fuente de la expresión, así que "no es una función" nombra el selector (`n`) o el valor (`undefined`), no `o.n` ni `f`; nunca muestra nombres de tipos CLR (objeto `[object Object]`, arreglo `[object Array]`, cadena entre comillas).

## Alcance

- Lecturas de miembros de `null`/`undefined` y desestructuración de una fuente nula: ver [`null-reads.md`](null-reads.md). La llamada `o.m()` lanza en ambos modos de `ThrowOnNullishMemberRead` porque es una llamada, no una lectura.
- Llamadas opcionales (`o?.m()`, `o.m?.()`, `o?.a.b.c()`) devuelven `undefined` sin lanzar.
- Llamadas y `delete` sobre receptores válidos, métodos de objetos del anfitrión, etiquetas de método separadas (`TypedDotTag`) y los callbacks nativos con callee nulo (`Array.from(x, null)`, `sort(null)`, `reduce`) conservan sus mensajes (`Value 'null' is not callable` desde dentro de un builtin).

## Receptores tipados

Una llamada de instancia tipada se compila como llamada directa (`C::m`, `Array::map`, `String::...`) sin despacho dinámico. Esas llamadas, y los getters tipados, llevan una guardia de receptor bajo la opción `ThrowOnNullishMemberRead` (activada por defecto): `c!.m()`, `a!.map(f)`, `s!.toUpperCase()`, `m!.get(k)`, `d!.getTime()` y `c!.p` con el receptor nulo lanzan `TypeError: Cannot read properties of null (reading 'm')` antes de evaluar los argumentos (ver [`null-reads.md`](null-reads.md)). Con la opción desactivada el método de clase se ejecuta con `this` nulo y `a!.map(f)` lanza `InvalidOperationException` del anfitrión ("'Array::map' requires an array receiver, got null").

El comportamiento de llamadas y `delete` es incondicional.
