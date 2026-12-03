# La cadena opcional se corta entera

`a?.b.c(x())` evalúa `a`; si es `null` o `undefined`, toda la cadena vale `undefined` y no se evalúa nada más: ni `.b`, ni `.c`, ni los argumentos ni los operandos de índice (`lobby?.members.map(f)` con `lobby` nulo no llama a `map`, y `a?.[tick()]` no evalúa `tick()`).

## Semántica

| Forma | Resultado |
|---|---|
| `l?.members.map(f)`, `l?.a.b.c.d()`, `l?.[i].x`, `l?.m(g())`, `l?.["k"](g())` con `l` nulo | `undefined`; no se evalúa nada tras `?.` |
| `a?.b!.c` | `!` no corta la cadena; con `a` nulo da `undefined` |
| `a?.b?.c`, `a?.[b?.c]`, `a?.m(b?.c)` | cada `?.` prueba su valor; una cadena dentro de un argumento o índice es independiente |
| `f?.(x())`, `o.m?.()` | `f` nulo: `undefined` y sin argumentos; dentro de una cadena sale de toda ella |
| `delete a?.b`, `delete a?.b.c` | `true` sin evaluar el resto |
| `(a?.b).c`, `(a?.b)[i]` | el paréntesis termina la cadena: si `a?.b` es nulo o `undefined` lanza `TypeError` |
| `(a?.b)()` | el paréntesis termina la cadena: con `a` nulo lanza `TypeError` (con `a` presente conserva `this = a`) |
| campo con `null` real leído por la cadena (`l?.inner`, `inner: X \| null = null`) | `null` (el corte es `undefined`; no se mezclan) |
| `l?.d?.getTime()` con `d: Date \| null` nulo | `undefined` |

Una propiedad ausente de un objeto `any` se lee `undefined` también a través de la cadena. `await` dentro de la cadena funciona.

## Tipos

Cada eslabón se tipa con su tipo normal; solo la raíz de la cadena añade `| undefined` (se muestra `T?`). El paréntesis también hace raíz.

- `const q: number = l?.arr.length` es un error; `?? 0` lo resuelve.
- `l?.real!.v` mantiene `| undefined` en la raíz; `l?.v!` es `T`, como en TypeScript (en ejecución sigue siendo `undefined`).
- Una cadena que termina en campo `X \| null` da `X \| null \| undefined`.

Errores de parser, uno por forma: `l?.v = 2`, `l?.v += 1`, `l?.v++`, `++l?.v`, `[l?.v] = xs`, `({ p: l?.v } = o)`, `l?.a.b = 1` («The left-hand side of an assignment cannot be an optional chain»), `new a?.b()` («Invalid optional chain from new expression») y la plantilla etiquetada sobre una cadena. El parser no acepta `for (a?.b of xs)`.

## Implementación

- Parser: cada eslabón de `Member`/`Index`/`Call`/`!` lleva `ContinuesChain` (sigue a un `?.` de la misma secuencia postfija) e `IsChainRoot` (último eslabón). Un paréntesis empieza secuencia nueva. Ayudas públicas en `OptionalChain`.
- Binder: el tipo `T?` se pone solo en la raíz; `(a?.b).c` y `(a?.b)()` se marcan para el control de ejecución.
- IR (`IRGenerator.OptionalChain.cs`): la raíz evalúa y prueba, en orden, el valor delante de cada `?.` (se guarda en una temporal y un `NullCheck` salta a un único bloque de salida que carga `undefined`, o `true` en `delete`); después genera la cadena con normalidad leyendo esas temporales. Todos los saltos salen a la profundidad de pila de entrada, sea cual sea la especialización (string, Map, Set, Date, bigint) y haya o no `await` en un argumento. `o.m?.()` prueba el valor de la llamada en `GenerateOptionalCall`.
- Verificación: `ChainDepthVerifier` (en `BytecodeCompiler`, para las funciones con cadena) recorre el bytecode con el contrato de pila del verificador de generadores y falla ante una unión de pila inconsistente. Activo en Debug; en Release se enciende con `ChainDepthVerifier.Enabled = true`. Las funciones con un opcode sin contrato de pila se cuentan como omitidas (`SkippedFunctions`); un generador con regiones usa su propio verificador.

## Límites

- Leer un miembro de `null`/`undefined` fuera de una cadena sigue las reglas de [`null-reads.md`](null-reads.md); el paréntesis `(a?.b).c`, `(a?.b)[i]` y `(a?.b)()` lanza siempre.
- `yield` es una sentencia, así que no puede quedar dentro de una cadena; `await` sí.
- `f?.()` sobre un tipo `(() => T) \| null` tiene tipo `void`, por lo que no admite `.miembro` encima; `o.m?.()` sobre un método gestionado y `obj["metodo"](x)` sobre una clase tipada no están soportados.
- `delete a?.f()` es un `delete` no referencial que devuelve `false`.
