# RT-59: tipo esperado a través de uniones para literales

Cambios visibles para los programas TypeScript. Es solo de compilación: los programas que ya compilaban producen el mismo IR y el mismo bytecode; los que antes fallaban con `Array element 1 has type ...` o `cannot assign 'number[] | null[]' ...` ahora compilan. Pruebas: `UnionLiteralContextTests`.

## Qué cambia

Un literal fresco (arreglo u objeto) toma su tipo esperado del tipo declarado también cuando este es una unión o un parámetro opcional. Declaraciones, `return`, campos, asignaciones y valores por defecto ya lo hacían para `T[] | null`; los argumentos de llamada no. Ahora todos pasan por el mismo punto (`PickContextualMember`):

| Código | Antes | Ahora |
|---|---|---|
| `f([9])` con `T[] \| null`, `T[] \| undefined`, `T[] \| undefined \| null`, `Array<T> \| null`, `o?: T[] \| null` | `Array element 1 has type '9', expected 'number[] \| null'` | compila |
| `f([1, 2])` con `number[] \| string[]`, `string[] \| null \| number[]`, `number[][] \| null`, `{ a: T[] } \| null`, `Record<string, T[]> \| null` | error | compila |
| `new K([1, 2, 3])` con `constructor(items: number[])` (sin unión) y `new K({ a: [1, 2] })`, `new C((x) => x + 1, [1])` | `cannot assign 'int32[]' to parameter 'items' of type 'number[]'` | compila; también `super([..])` |
| `const r: number[] = a == null ? [1, 2] : a`; `f(a != null ? a : [7])` | `cannot assign int32[] to number[]` | compila (la rama conserva el tipo esperado aunque el estrechamiento por `null` la envuelva) |
| `const s: S = { k: "a", v: [1, 2] }` y `f({ k: "a", v: [1, 2] })` con `S = A \| B` de interfaces con discriminante literal, o miembros distinguibles por nombres de propiedad | `cannot assign Object to ...` | compila |
| `f([1, "a"])` con `[number, string] \| [number, string, boolean]`, `[number, string] \| number[]`; `const t: [number, string] \| [number] = [1, "a"]` y su `return` | error | compila |

## Cómo se elige el miembro

1. Se quitan `null`, `undefined`, `never` y `T?` en todos los niveles (el parámetro opcional llega como `Nullable(Union)`). Si queda un solo miembro, ese es el tipo esperado.
2. Si quedan varios: un literal de arreglo toma, en el orden de la unión, el primer miembro `T[]` cuyos elementos encajan sintácticamente, o el primer miembro tupla de igual aridad cuyas posiciones encajan (un `...spread` desactiva la elección de tupla). Un literal de objeto filtra los miembros interfaz por los valores literales de sus propiedades (`k: "a"`) y luego por los nombres de propiedad; solo gana una coincidencia única.
3. Si no hay miembro único, la unión queda intacta y los diagnósticos son los de siempre. La elección nunca inventa un miembro: solo cambia el tipo esperado con el que se enlaza el literal, y luego el literal debe cumplirlo.

## Lo que sigue siendo error

- Literales incorrectos: `f(["a"])` con `number[] | null`, `f([1])` con `string[] | null`, `[1, "a"]` con `number[] | string[]`, `f({ a: ["x"] })` con `{ a: number[] } | null`, `{ k: "a", v: ["x"] }`, `{ k: "b", v: [1] }`, discriminante desconocido, propiedad sobrante, aridad o posición incorrecta de una tupla, `new K(["a"])`, `new K()`, `new K([1], [2])`, `null` a `number[]`.
- Las variables siguen siendo invariantes (RT-46): `const s: int32[] = [1, 2]; f(s)` con `number[] | null` falla, igual que `const s = [1, 2]`. Solo los literales frescos reciben tipo esperado.

## Constructores

`new K(args)` enlaza los argumentos con los tipos de parámetro del constructor propio de `K`, como una llamada. Se mantiene el enlace sin tipo esperado para: `new Map([[k, v]])` (literal de entradas), clases sin constructor propio, y parámetros genéricos sin resolver (`new Box<number>([1])` conserva su comportamiento). `new Uint8Array([8, 0])`, `Set`, `Error` y subclases sin constructor no cambian.

## Límites documentados

- Llamadas con sobrecargas: `f([1, 2])` con las firmas `f(number[])` y `f(string[])` sigue fallando (`No overload matches call`), porque el literal se enlaza antes de elegir la sobrecarga y no tiene tipo esperado. Con una sola firma o una unión funciona. Pendiente como ticket aparte.
- Arreglos de miembros de enum: `const a: E[] = [E.A]` falla (`Array element 1 has type 'number', expected 'E'`) incluso en una declaración simple; ya fallaba y ahora es lo siguiente que se ve.
- Una clase derivada sin constructor propio no tiene tipos de parámetro (`ctorParams` nulo): sus argumentos siguen sin tipo esperado, y en ejecución los argumentos del constructor base se pierden (`class D extends B {}`; `new D([1, 2])`), igual que antes. Pendiente aparte.
- `new A<T>([1, 2])` con `constructor(x: T[])` no infiere `T` desde el literal (ya era así).
- Dispersión (`new K(1, ...xs)`) hacia un parámetro rest: sin cambio.
- Tuplas: un literal que no encaja con ningún miembro de una unión de tuplas no siempre se rechaza (`const t: [number, string] | [number] = [1, 2]` compila en la base y ahora); la unión queda sin elegir y el chequeo posterior es laxo. Con un único miembro tupla se rechaza como siempre.
- El discriminante se compara por valor textual: `1` y `"1"` se consideran iguales al elegir miembro (`A.k: 1` frente a `B.k: "1"` se resuelve bien en ambos sentidos). Solo se consideran miembros interfaz; las uniones de clases o `Record` no se tocan.

## Impacto en el anfitrión

Ninguno en tiempo de ejecución ni en el formato de imagen. Los scripts del GC (`SKYNET server/GC/570`, 24 módulos) compilan a bytecode idéntico antes y después.
