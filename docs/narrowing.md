# RT-10: estrechamiento de tipos (variables, rutas `this.x` / `a.b.c`)

El binder estrecha `T | null | undefined` dentro de la región donde una condición lo garantiza. Antes solo funcionaban `x !== null`
sobre locales/parámetros y rutas `a.b`, sin `this`, sin truthiness, sin `typeof`, y una asignación dentro de la región se comprobaba contra el tipo estrecho.

## Qué estrecha

| Forma | Efecto |
|---|---|
| `x !== null`, `!= null`, `=== null`, `!== undefined`, `== undefined` | `!==`/`===` estrictos quitan solo `null` o solo `undefined` de una unión; `==`/`!=` quitan ambos; `T?` se trata como ambos |
| `if (x)`, `if (!x)`, `!!x`, `a ? b : c`, `a && b`, `a \|\| b`, `while`/`for` (cuerpo) | rama verdadera sin null/undefined; la falsa conserva el tipo original (0, `""` y `false` también son falsos) |
| `typeof x === "string"` (`number`, `boolean`, `bigint`, `undefined`, `object`, `function`) | `!==`, `==`, `!=`, operandos invertidos; `typeof null` es `"object"`, así que `"object"` conserva `null`; `any`/`unknown`/parámetros de tipo no cambian |
| Salida anticipada: `if (c) return/throw/break/continue;` o `else` que sale | estrecha el resto del bloque; las rutas de miembro duran hasta el final del bloque que contiene el `if` |
| Rutas: `x`, `this.x`, `a.b.c`, `x!.y` | `?.` en la ruta no estrecha (en lectura se acepta); índices `a[0]` no estrechan |

## Identidad

Las rutas se indexan por **símbolo raíz** (o la clase de `this`) y los nombres de miembro, no por texto: un `o` interior que sombrea al
exterior, o `this` de una clase anidada, no heredan el estrechamiento.

## Tipo declarado e invalidación

El tipo declarado se conserva (`Symbol` estrechado guarda su tipo declarado). Una asignación dentro de la región se comprueba contra el tipo
declarado (`if (x !== null) { x = null; }` compila) y **mata** el estrechamiento de esa variable o ruta, de sus descendientes y, si es una
variable, de toda ruta que parta de ella. Matan: `=`, `&&=`, `||=`, `??=` (el parser actual no acepta aún estas tres), asignación
desestructurada y `delete`. No matan: `++`/`--` y `+=` aritmético (siguen siendo numéricos), llamadas a métodos (`this.reset()` no
invalida `this.l`, igual que TypeScript) ni escrituras por un alias (`const t = this; t.l = null`; hueco documentado).
Una condición que escribe lo que prueba (`x !== null && (x = y) === null`) no estrecha lo escrito.

## Bucles y funciones

- Antes de enlazar condición y cuerpo de `while`, `do`, `for`, `for...of`, `for...in`, se matan las rutas y variables que el cuerpo (o el
  incremento) escribe: `if (x !== null) { while (c) { x.m; x = null } }` ya no compila. El kill sobrevive al bucle.
- Un cuerpo de función (lambda, método, accesor, constructor) no ve el estrechamiento de rutas de miembro hecho fuera, ni el de una
  variable que se asigna en algún sitio (`let`, parámetro reescrito). Las `const` y las variables nunca reasignadas lo conservan.
  Una asignación dentro de la lambda mata el estrechamiento en el punto de definición (conservador; no "arreglar").

## Sondeo silencioso

Calcular candidatos de estrechamiento reenlaza el miembro de la condición; ahora lo hace sin diagnósticos, así que un miembro erróneo en
`if`, `&&`, ternario, `while` o `!x` da un solo error (antes dos).

## No cubierto

Estrechamiento por asignación (`x = new L()` no estrecha a `L`), `a[0]`/`a["k"]` como ruta, `in` sobre rutas, alias, estrechamiento tras
`switch` sin llaves (el guardia dentro de un `case` sin bloque no persiste), parámetros posteriores a la última asignación en lambdas.
Los 3 casos inseguros del prototipo están cubiertos por pruebas que no compilan.

Pruebas: `NarrowingPropertyPathTests`, `NarrowingEarlyExitTests`, `NarrowingInvalidationTests`.
