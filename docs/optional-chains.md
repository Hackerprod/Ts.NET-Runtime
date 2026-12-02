# RT-11: la cadena opcional se corta entera

`a?.b.c(x())` evalúa `a`; si es `null` o `undefined`, toda la cadena vale `undefined` y no se evalúa nada más: ni `.b`, ni `.c`, ni los argumentos ni los operandos de índice. Antes solo el eslabón `?.` se saltaba su propio acceso y el resto seguía ejecutándose (`lobby?.members.map(f)` con `lobby` nulo llamaba a `map` sobre `undefined`, y `a?.[tick()]` evaluaba `tick()`).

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
| `l?.d?.getTime()` con `d: Date \| null` nulo | `undefined` (antes: «Receiver is not a Date») |

Una propiedad ausente de un objeto `any` sigue leyéndose `undefined` (RT-25) también a través de la cadena.

## Tipos

Cada eslabón se tipa con su tipo normal; solo la raíz de la cadena añade `| undefined` (se muestra `T?`). El paréntesis también hace raíz. Consecuencias visibles:

- `const q: number = l?.arr.length` ahora es un error (antes compilaba porque solo el eslabón `?.` envolvía el tipo); `?? 0` lo arregla.
- `l?.inner?.self().v` compila (antes: «No member 'v' on type 'void'»).
- `l?.real!.v` mantiene `| undefined` en la raíz; `l?.v!` es `T`, como en TypeScript (en ejecución sigue siendo `undefined`).
- Una cadena que termina en campo `X \| null` da `X \| null \| undefined`.

Errores de parser, uno solo por forma: `l?.v = 2`, `l?.v += 1`, `l?.v++`, `++l?.v`, `[l?.v] = xs`, `({ p: l?.v } = o)`, `l?.a.b = 1` («The left-hand side of an assignment cannot be an optional chain»), `new a?.b()` («Invalid optional chain from new expression») y la plantilla etiquetada sobre una cadena (ya existía). `for (a?.b of xs)` y `??=` no los acepta el parser actual.

## Implementación

- Parser: cada eslabón de `Member`/`Index`/`Call`/`!` lleva `ContinuesChain` (sigue a un `?.` de la misma secuencia postfija) e `IsChainRoot` (último eslabón). Un paréntesis empieza secuencia nueva. Ayudas públicas en `OptionalChain`.
- Binder: el tipo `T?` se pone solo en la raíz; `(a?.b).c` y `(a?.b)()` se marcan para el control de ejecución.
- IR (`IRGenerator.OptionalChain.cs`): la raíz evalúa y prueba, en orden, el valor delante de cada `?.` (se guarda en una temporal y un `NullCheck` salta a un único bloque de salida que carga `undefined`, o `true` en `delete`); después genera la cadena con normalidad leyendo esos valores de las temporales. Así todos los saltos salen a la profundidad de pila de entrada, sea cual sea la especialización (string, Map, Set, Date, bigint) y haya o no `await` en un argumento. `o.m?.()` prueba el valor de la llamada en `GenerateOptionalCall`.
- Verificación: `ChainDepthVerifier` (en `BytecodeCompiler`, para las funciones con cadena) recorre el bytecode con el contrato de pila del verificador de generadores y falla ante una unión de pila inconsistente. Activo en Debug; en Release se enciende con `ChainDepthVerifier.Enabled = true` (los tests lo hacen). Las funciones con un opcode sin contrato de pila se cuentan como omitidas (`SkippedFunctions`); un generador con regiones usa su propio verificador.

## Límites conocidos (previos, no cambian)

- Leer un miembro de `null`/`undefined` no lanza en este motor (`u.v` da `undefined`); solo `(a?.b).c`, `(a?.b)[i]` y `(a?.b)()` (con `a` nulo) lanzan, porque el paréntesis lo exige.
- `yield` es una sentencia (no recibe valor), así que no puede quedar dentro de una cadena; `await` sí y está probado entre la comprobación y el final de la cadena.
- `f?.()` sobre un tipo `(() => T) \| null` tiene tipo `void` (limitación previa de la llamada opcional), por lo que no admite `.miembro` encima; `o.m?.()` sobre un método gestionado y `obj["metodo"](x)` sobre una clase tipada fallan igual que antes.
- `delete` sobre una llamada (`delete a?.f()`) sigue siendo un `delete` no referencial que devuelve `false`.
- Cambio de comportamiento en pruebas: `nil?.extra(arg())` sobre un receptor nulo ya no lanza «Function 'extra' not found» (`NativeStringBoxTests`, antes `ArbitraryUnbrandedOptionalCallRetainsLegacyDispatch`).
