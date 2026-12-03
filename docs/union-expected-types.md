# Tipo esperado a través de uniones para literales

Es solo de compilación: no cambia el IR, el bytecode ni la imagen.

## Qué hace

Un literal fresco (arreglo, objeto o tupla) toma su tipo esperado del tipo declarado también cuando este es una unión o un parámetro opcional, en declaraciones, `return`, campos, asignaciones, valores por defecto y argumentos de llamada (`PickContextualMember`):

| Código | Resultado |
|---|---|
| `f([9])` con `T[] \| null`, `T[] \| undefined`, `T[] \| undefined \| null`, `Array<T> \| null`, `o?: T[] \| null` | compila |
| `f([1, 2])` con `number[] \| string[]`, `string[] \| null \| number[]`, `number[][] \| null`, `{ a: T[] } \| null`, `Record<string, T[]> \| null` | compila |
| `new K([1, 2, 3])` con `constructor(items: number[])`, `new K({ a: [1, 2] })`, `new C((x) => x + 1, [1])`, `super([..])` | compila |
| `const r: number[] = a == null ? [1, 2] : a`; `f(a != null ? a : [7])` | compila (la rama conserva el tipo esperado aunque el estrechamiento por `null` la envuelva) |
| `const s: S = { k: "a", v: [1, 2] }` y `f({ k: "a", v: [1, 2] })` con `S = A \| B` de interfaces con discriminante literal, o miembros distinguibles por nombres de propiedad | compila |
| `f([1, "a"])` con `[number, string] \| [number, string, boolean]`, `[number, string] \| number[]`; `const t: [number, string] \| [number] = [1, "a"]` y su `return` | compila |

## Cómo se elige el miembro

1. Se quitan `null`, `undefined`, `never` y `T?` en todos los niveles (el parámetro opcional llega como `Nullable(Union)`). Si queda un solo miembro, ese es el tipo esperado.
2. Si quedan varios: un literal de arreglo toma, en el orden de la unión, el primer miembro `T[]` cuyos elementos encajan sintácticamente, o el primer miembro tupla de igual aridad cuyas posiciones encajan (un `...spread` desactiva la elección de tupla). Un literal de objeto filtra los miembros interfaz por los valores literales de sus propiedades (`k: "a"`) y luego por los nombres de propiedad; solo gana una coincidencia única.
3. Si no hay miembro único, la unión queda intacta y los diagnósticos son los habituales. La elección solo cambia el tipo esperado con el que se enlaza el literal, que luego debe cumplirlo.

## Sigue siendo error

- Literales incorrectos: `f(["a"])` con `number[] | null`, `f([1])` con `string[] | null`, `[1, "a"]` con `number[] | string[]`, `f({ a: ["x"] })` con `{ a: number[] } | null`, `{ k: "a", v: ["x"] }`, `{ k: "b", v: [1] }`, discriminante desconocido, propiedad sobrante, aridad o posición incorrecta de una tupla, `new K(["a"])`, `new K()`, `null` a `number[]`.
- Las variables son invariantes: `const s: int32[] = [1, 2]; f(s)` con `number[] | null` falla. Solo los literales frescos reciben tipo esperado.
- `[T]` es una tupla de un elemento, no `T[]`: con `[number, string] | [number]`, `f([1])` y `f([1, "a"])` compilan y `f([1, 2])`, `f([])` y `new K([1, 2])` son error, como en tsc; para una lista se escribe `T[]` (el error de aridad lo sugiere). Con uniones de tuplas, un literal que no encaja en ningún miembro es error, también como argumento de llamada o de `new`.

## Constructores

`new K(args)` enlaza los argumentos con los tipos de parámetro del constructor propio de `K`, como una llamada; una clase derivada sin constructor propio usa los parámetros reenviados ([`derived-ctor-forwarding.md`](derived-ctor-forwarding.md)). Se mantiene el enlace sin tipo esperado para `new Map([[k, v]])` (literal de entradas) y los parámetros genéricos sin resolver (`new Box<number>([1])`).

Como los argumentos de `new` se comprueban contra los tipos de parámetro, son error (igual que en tsc y que la misma llamada como función): una propiedad sobrante en un literal de objeto (`new K({ a: 1, b: "x", c: 2 })` con `constructor(p: P)`), una lambda que devuelve el tipo equivocado (`new K((x) => "a")` con `constructor(f: (x: number) => number)`) y una lambda que devuelve el arreglo equivocado (`new K(() => ["a"])`).

## Límites

- Llamadas con sobrecargas: `f([1, 2])` con las firmas `f(number[])` y `f(string[])` falla (`No overload matches call`), porque el literal se enlaza antes de elegir la sobrecarga. Con una sola firma o una unión funciona.
- Arreglos de miembros de enum: `const a: E[] = [E.A]` falla (`Array element 1 has type 'number', expected 'E'`), también en una declaración simple.
- `new A<T>([1, 2])` con `constructor(x: T[])` no infiere `T` desde el literal.
- Dispersión (`new K(1, ...xs)`) hacia un parámetro rest: sin tipo esperado.
- Un literal pasado a un parámetro genérico de tupla (`g<T>(x: [T])`, `g([1])`) no infiere `T`: se pasa una variable tipada o `g<number>([1])`.
- Una variable de tipo arreglo se asigna a una tupla sin comprobar la longitud; solo los literales comprueban la aridad.
- El discriminante se compara por valor textual: `1` y `"1"` se consideran iguales al elegir miembro. Solo se consideran miembros interfaz; las uniones de clases o `Record` no se tocan.
