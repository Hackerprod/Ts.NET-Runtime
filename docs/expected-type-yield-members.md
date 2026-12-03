# Tipo esperado en `yield`, miembros de arreglo, constructores y `satisfies`

Es solo de compilación: no cambia el IR, la imagen ni la API pública; el bytecode cambia únicamente cuando el literal contiene una flecha, cuyos parámetros toman el tipo esperado (con un parámetro `int32` la aritmética se acota a 32 bits como en una declaración con tipo).

## Qué hace

Un literal fresco (arreglo, objeto o tupla, también a través de `?:`, `||`, `&&` y `??`) toma su tipo esperado de:

| Posición | Tipo esperado |
|---|---|
| `yield` en una función generadora anotada `Generator<T>`, `Iterable<T>`, `IterableIterator<T>`, `Iterator<T>` (y sus variantes `Async`) | `T` |
| argumentos de `push` y `unshift` | el tipo de elemento del receptor |
| primer argumento de `includes`, `indexOf`, `lastIndexOf` y `fill`; elementos de `splice` y `toSpliced` (desde el tercer argumento); segundo argumento de `with` | el tipo de elemento del receptor |
| `new Set<T>([...])` | `T[]` |
| `new C<A>(...)` con argumentos de tipo explícitos | los parámetros del constructor con `A` aplicado |
| `[...] satisfies T` cuando `T` es una tupla o un arreglo de tuplas | `T` |

```ts
function* g(): Generator<[string, number]> { yield ["a", 1]; }
const rows: [string, number][] = [];
rows.push(["b", 2]);
const pair = ["c", 3] satisfies [string, number];
```

El literal se comprueba con las mismas reglas que en una declaración (tipo de cada posición, aridad, propiedades que faltan o sobran), por lo que un literal incorrecto sigue siendo error.

## Límites

- Un operando de `yield` o un argumento de miembro de arreglo que no es un literal no se comprueba contra el tipo declarado.
- Un literal con `...spread`, de objeto o de arreglo, en cualquier nivel se enlaza sin tipo esperado.
- Si el tipo esperado contiene un `enum` o un numérico con tamaño (`int8`, `uint8`, `int16`, `uint16`, `uint32`, `uint64`, `float32`, `decimal`) el literal se enlaza sin tipo esperado.
- `concat` no da tipo esperado, porque acepta un elemento o un arreglo de elementos.
- `as` no da tipo esperado, porque es una comprobación de comparabilidad y no de asignabilidad.
- Un constructor sin constructor propio (clase derivada) o con un parámetro `...rest` no da tipo esperado.
- El tipo de elemento del generador se lee de la anotación escrita, de modo que un alias de `Generator<T>` no lo aporta.
- Un literal de tipos mezclados sin anotación (`function* g() { yield ["a", 1]; }`) sigue siendo error.
- Los elementos opcionales de una tupla no se tratan como opcionales en la aridad (ver [`union-expected-types.md`](union-expected-types.md)).
- `||` y `&&` solo pasan el tipo esperado al operando derecho.
- `map` y `flatMap` no pasan tipo esperado al literal que devuelve la lambda.
- `Array.of` y los argumentos de tipo explícitos de miembros de arreglo no dan tipo esperado.
- La anotación de un `const` con una flecha no da tipo esperado al cuerpo de la flecha.
- `yield*`, `yield` como expresión y los métodos generadores de clases u objetos no están soportados.
