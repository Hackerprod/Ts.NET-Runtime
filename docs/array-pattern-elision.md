# Elisión en patrones de desestructuración de arreglos

Solo afecta a la sintaxis aceptada: sin cambio de bytecode ni de versión de imagen.

## Comportamiento

Un patrón de arreglo puede saltar elementos con una coma vacía:

```ts
const [, b] = list;            // segundo elemento
const [a, , c] = list;         // primero y tercero
[, , x] = list;                // forma de asignación
const [p, , ...r] = list;      // el resto empieza en el índice 2
function f([, b]: number[]) {} // parámetros, flechas (también async)
for (const [, v] of map) {}    // cabeza de for...of
```

Funciona con valores por defecto (`[a = 5, , c = 6]`), anidados (`[, [, y]]`), objetos dentro del arreglo (`[{ x }, , { y }]`), destinos que son miembros (`[, o.x] = l`, `[, a[1]] = l`), tuplas y cadenas como fuente. La fuente se evalúa una vez. Una coma final no es un hueco: `[a,]` no tiene huecos, `[a, ,]` tiene uno, `[,]` uno y `[, ,]` dos.

## Literales

Un literal con huecos (`[4, , 7]`) es error (`Unexpected token: Comma ','`) en cualquier contexto que no sea un patrón (inicializador, argumento, valor por defecto de parámetro, valor de propiedad, spread, condicional, receptor de `.map`, cuerpo de flecha) y también cuando es el lado derecho de un patrón (`const [a] = [1, , 2]`). Los literales dispersos reales no se soportan.

## Diseño

- Sintaxis: `OmittedExpressionSyntax : ExpressionSyntax` (rango de ancho cero en la coma del hueco, sin hijos), guardado en `ArrayLiteralExpressionSyntax.Elements`; la posición en la lista es el índice de origen, así que el resto de `[a, , ...r]` es `slice(2)`. `SyntaxNodeType.OmittedExpression` se añade **al final** del enum para no mover los valores existentes. Los recorridos externos sobre `Elements` pueden ver ahora ese nodo; los de este repositorio (`ErrorPatternBindings`, `CheckAssignmentTarget`, `Binder.Narrowing`) caen en su rama por defecto.
- Parser: `ParseArrayLiteral` registra el hueco con el diagnóstico habitual, anotado en `_arraySeparatorDiagnostics`. `DiscardBindingSeparatorDiagnostics` lo elimina cuando el literal resulta ser un patrón de declaración o de asignación.
- Binder: `BindDestructuringDeclarationPattern` y `BindDestructuringAssignmentPattern` saltan los elementos omitidos. `BindExpression` rechaza un hueco que llegue a una expresión con `Array holes are only supported in destructuring patterns`.
- IR y VM: nada. Los patrones se reducen a `BoundIndexExpression(fuente, i)`; los elementos saltados no emiten nada.

## Casos límite

- Un hueco dentro del valor por defecto de un patrón (`const [a = [1, , 2]] = x`, `{ a = [1, , 2] } = o`, valor por defecto de un parámetro patrón) lo informa el binder con `Array holes are only supported in destructuring patterns` en la misma columna; fuera de un patrón es `Unexpected token: Comma ','`.
- `[a, , 1] = x` y `const [a, , 1] = x`: `Invalid destructuring ... target`, igual que sin hueco.
- `const [a, ...r,] = x` (coma tras el resto) se acepta; JavaScript lo rechaza.
- `[, a] = x` con `x` de tipo `any` o un generador lee `undefined`, igual que `[a, b] = x` (ver [`iteration-nullish.md`](iteration-nullish.md)); con un `Set`, un `Map` o una cadena de tipo estático cada hueco avanza una posición.
