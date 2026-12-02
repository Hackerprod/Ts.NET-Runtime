# RT-60: literales en propiedades de objetos

Cambio visible para los programas TypeScript, solo de compilación: el bytecode de los programas que ya compilaban no cambia (verificado sobre los 25 módulos de `GC/570`: SHA-256 idéntico).

## Qué cambia

Una propiedad de un literal de objeto sin tipo esperado ya no guarda el tipo literal del valor. `const o = { n: 0 }` tiene `n: int32` (antes `0`), así que `o.n = 5`, `o.n++` y `o.n += 2` compilan. Antes fallaban con `Cannot assign 'x' to variable of type 'literal'`.

| Valor | Tipo de la propiedad |
|---|---|
| `0`, `4006`, `-1` | `int32` |
| `1.5` | `number` |
| `"x"`, `` `t` `` | `string` |
| `true` | `bool` |
| `1n` | `bigint` |
| `c ? 1 : 2` | `int32` |

Vale también para objetos anidados, arreglos de objetos (`[{ n: 0 }]`), el resultado de un spread (`{ ...a, m: 1 }`), `id({ n: 0 })`, inicializadores de campos de clase y el retorno inferido de una función.

La regla es la de un literal fresco (RT-53): solo se ensancha un literal escrito en el propio objeto. Lo leído de una variable, un miembro, un índice o una llamada conserva su tipo; por eso `const s = "a"; const o = { s }` deja `o.s` con tipo `"a"` (límite conocido: una constante inicializada con un literal y una declarada con tipo literal no se distinguen).

## Por qué int32 y no number

Un literal entero se ensancha a `int32`, su tipo base, igual que los elementos de `[1, 2]`. **No** coincide con `let x = 0`, que es `float64`. El motor ya era inconsistente entre ambos; los campos de objeto siguen al arreglo porque ensanchar a `number` rompe el patrón de constantes de ruta (`const Routes = { Join: { requestId: 4006 } }` pasado a un parámetro con `requestId: int32`) y cambia la aritmética de campos de int32 a float64 (el prototipo con `number` rompía pruebas de `InterpreterTests` sobre incrementos y asignaciones de miembros). Ensanchar a `number` queda para RT-60b.

## Límites (siguen siendo error, ahora con texto `int32`)

Con `const o = { n: 0 }`:

- `o.n = 2.5`, `o.n += 0.5`, `o.n /= 2`, `o.n = o.n / 2`
- `o.n = Date.now()`, `Math.floor(x)`, `Math.round(x)`, `parseInt(s)`
- `let a = 3; o.n = a * 2` (`a` es `number`), una variable, parámetro o retorno `number`

Funcionan: `o.n = 4`, `o.n++`, `o.n += 2`, `o.n *= 2`, `o.n = arr.length`, `o.n = c ? 5 : 6`, `{ n: 1.5 }` seguido de `o.n = 2`. El contador de marcas de tiempo (`{ last: 0 }` y luego `Date.now()`) **no** queda resuelto: hay que declarar el tipo: `const o: { last: number } = { last: 0 }`.

### Comportamientos previos que ahora alcanzan a todo literal sin tipo

Fijados en `ObjectLiteralWideningTests` para que cambiarlos sea deliberado:

- Envoltura int32: `{ n: 2147483647 }` y `o.n++` da `-2147483648` (JS: `2147483648`); `{ n: 100000 }` y `o.n = o.n * o.n` da `1410065408`.
- Truncado por alias (problema conocido): un `Object` es compatible con `{ n: number }`, de modo que `g(o)` con `g(p: { n: number }) { p.n = 2.5 }` mete un float en la ranura int32 y las operaciones int32 lo leen truncado (`o.n + 1` da `3`, JS `3.5`). Pasa igual con `any`. Antes del cambio ocurría con cualquier objeto cuyo campo fuese `int32`; ahora es la forma por defecto de un literal entero sin tipo.

RT-60b: regla número-o-int32 para campos de literal ensanchado (ensanchar a `number` y permitir la compatibilidad float64 a int32 solo desde un objeto fresco, comprobando el marshalling del anfitrión), que cubre los límites y el truncado por alias.

## `as const`

Una aserción de tipo en el valor (`{ k: v as "a" | "b" }`, `{ k: "a" as const }`) conserva el tipo afirmado y no se ensancha. `{ ... } as const` y `[{ ... }] as const` enlazan el literal en contexto const: conserva los tipos literales, las propiedades son `readonly` (anidadas incluidas, también dentro de arreglos) y `C.n = 1` es `Cannot assign to readonly member 'n'`. Antes `as const` solo funcionaba porque nada ensanchaba. Los objetos `as const` del GC (`generated/dota.ts`, `modules/Auth.ts`) solo se leen.

## Sin cambios

Interfaces y tipos declarados (conservan uniones literales: `{ k: "a" | "b" }` acepta `o.k = "b"`), `Record<string, V>`, uniones discriminadas con tipo esperado (RT-59), miembros de enum, campos de clase con inicializador, `let x = 0`, `const k = "a"`. Un literal sin tipo pasado a una unión discriminada sigue siendo admitido (la compatibilidad `Object` a interfaz es laxa). Por la misma laxitud, un campo `string` se acepta donde se espera una unión literal simple: con `interface S { k: "a" | "b" }`, `const o = { k: "z" }; f(o)` ahora compila (antes se rechazaba porque `k` tenía el tipo literal `"z"`); fijado en `AnUntypedLiteralIsAcceptedByAPlainLiteralUnionFieldKnownLeniency`. Pruebas: `ObjectLiteralWideningTests`.
