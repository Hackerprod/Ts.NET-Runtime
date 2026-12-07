# Estrechamiento de tipos (variables, rutas `this.x` / `a.b.c`)

El binder estrecha `T | null | undefined` dentro de la región donde una condición lo garantiza.

## Qué estrecha

| Forma | Efecto |
|---|---|
| `x !== null`, `!= null`, `=== null`, `!== undefined`, `== undefined` | `!==`/`===` estrictos quitan solo `null` o solo `undefined` de una unión; `==`/`!=` quitan ambos; `T?` se trata como ambos |
| `if (x)`, `if (!x)`, `!!x`, `a ? b : c`, `a && b`, `a \|\| b`, `while`/`for` (cuerpo) | rama verdadera sin null/undefined; la falsa conserva el tipo original (0, `""` y `false` también son falsos) |
| `typeof x === "string"` (`number`, `boolean`, `bigint`, `undefined`, `object`, `function`) | `!==`, `==`, `!=`, operandos invertidos; `typeof null` es `"object"`, así que `"object"` conserva `null`; `any` y los parámetros de tipo no cambian |
| `typeof x === "string"` (`number`, `boolean`, `bigint`, `undefined`) sobre `unknown` | la rama verdadera toma ese tipo y la falsa sigue siendo `unknown`; vale en `if`, `&&`, `\|\|`, ternario y salida anticipada |
| Salida anticipada: `if (c) return/throw/break/continue;` o `else` que sale | estrecha el resto del bloque; las rutas de miembro duran hasta el final del bloque que contiene el `if` |
| Rutas: `x`, `this.x`, `a.b.c`, `x!.y` | `?.` en la ruta no estrecha (en lectura se acepta); índices `a[0]` no estrechan |

## Operandos de `&&` y `||`

El operando derecho recibe todas las guardas de su izquierda (`a != null && b != null && a.n + b.n > 3`). Una escritura en un operando posterior de la izquierda quita las guardas anteriores de lo escrito, y la guarda que sigue a la escritura vale (`typeof w === "number" && (w = "ab") !== null && typeof w === "string" && w + 1`).

## Identidad

Las rutas se indexan por **símbolo raíz** (o la clase de `this`) y los nombres de miembro, no por texto: un `o` interior que sombrea al exterior, o `this` de una clase anidada, no heredan el estrechamiento.

## Tipo declarado e invalidación

El tipo declarado se conserva. Una asignación dentro de la región se comprueba contra el tipo declarado (`if (x !== null) { x = null; }` compila) y **mata** el estrechamiento de esa variable o ruta, de sus descendientes y, si es una variable, de toda ruta que parta de ella. Matan: `=`, `&&=`, `||=`, `??=`, la asignación desestructurada y `delete`. No matan: `++`/`--` y `+=` aritmético, las llamadas a métodos (`this.reset()` no invalida `this.l`, igual que TypeScript) ni las escrituras por un alias (`const t = this; t.l = null`; límite). Una condición que escribe lo que prueba (`x !== null && (x = y) === null`) no estrecha lo escrito.

## Bucles y funciones

- Antes de enlazar condición y cuerpo de `while`, `do`, `for`, `for...of`, `for...in`, se matan las rutas y variables que el cuerpo (o el incremento) escribe: `if (x !== null) { while (c) { x.m; x = null } }` no compila. El kill sobrevive al bucle.
- Un cuerpo de función (lambda, método, accesor, constructor) no ve el estrechamiento de rutas de miembro hecho fuera, ni el de una variable que se asigna en algún sitio (`let`, parámetro reescrito). Las `const` y las variables nunca reasignadas lo conservan. Una asignación dentro de la lambda mata el estrechamiento en el punto de definición (conservador).

## Sondeo silencioso

Calcular candidatos de estrechamiento reenlaza el miembro de la condición sin emitir diagnósticos, así que un miembro erróneo en `if`, `&&`, ternario, `while` o `!x` da un solo error.

## No cubierto

Estrechamiento por asignación (`x = new L()` no estrecha a `L`), `a[0]`/`a["k"]` como ruta, `in` sobre rutas, alias, estrechamiento tras `switch` sin llaves (el guardia dentro de un `case` sin bloque no persiste) y parámetros posteriores a la última asignación en lambdas.

Sobre `unknown`:

- `typeof x === "object"`, `"function"` y `"symbol"` no lo estrechan, porque no hay un único tipo estático.
- `switch (typeof x)` no lo estrecha.
- Un parámetro de tipo `T` no se estrecha con `typeof`.
- Dos `typeof` unidos con `||` no forman la unión de sus tipos.
