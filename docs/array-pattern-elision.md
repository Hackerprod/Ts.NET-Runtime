# RT-67: elisión en patrones de desestructuración de arreglos

Cambio visible solo en sintaxis aceptada. Sin cambio de bytecode ni de versión de imagen, y sin cambio de diagnósticos para los programas que ya compilaban.

## Qué cambia

Un patrón de arreglo puede saltar elementos con una coma vacía:

```ts
const [, b] = list;            // segundo elemento
const [a, , c] = list;         // primero y tercero
[, , x] = list;                // forma de asignación
const [p, , ...r] = list;      // el resto empieza en el índice 2
function f([, b]: number[]) {} // parámetros, flechas (también async)
for (const [, v] of map) {}    // cabeza de for...of
```

Antes todas daban `Unexpected token: Comma ','`. Funcionan con valores por defecto (`[a = 5, , c = 6]`), anidados (`[, [, y]]`), objetos dentro del arreglo (`[{ x }, , { y }]`), destinos que son miembros (`[, o.x] = l`, `[, a[1]] = l`), tuplas y cadenas como fuente. La fuente se evalúa una vez. Una coma final no es un hueco: `[a,]` no tiene huecos, `[a, ,]` tiene uno, `[,]` uno y `[, ,]` dos.

## Sin cambio en literales

Un literal con huecos (`[4, , 7]`) sigue siendo error con el mismo texto y la misma columna, en cualquier contexto que no sea un patrón (inicializador, argumento, valor por defecto de parámetro, valor de propiedad, spread, condicional, receptor de `.map`, cuerpo de flecha) y también cuando es el lado derecho de un patrón (`const [a] = [1, , 2]`). Los literales dispersos reales siguen fuera de alcance (la VM tiene soporte de huecos; podría ser un ticket posterior).

## Diseño

- Sintaxis: `OmittedExpressionSyntax : ExpressionSyntax` (rango de ancho cero en la coma del hueco, sin hijos), guardado en `ArrayLiteralExpressionSyntax.Elements`; la posición en la lista es el índice de origen, así que el resto de `[a, , ...r]` es `slice(2)` sin trabajo adicional. Como el `OmittedExpression` de TypeScript; evita elementos `null` (cada recorrido de `Elements` los desreferenciaría). `SyntaxNodeType.OmittedExpression` se añade **al final** del enum, para no mover los valores numéricos de los miembros existentes.
- Parser: `ParseArrayLiteral` registra el hueco y el mismo diagnóstico histórico, anotado en `_arraySeparatorDiagnostics`. `DiscardBindingSeparatorDiagnostics` (el mecanismo de la coma que falta) lo elimina cuando el literal resulta ser un patrón de declaración o de asignación. Un literal normal conserva el error.
- Binder: los dos casos de arreglo (`BindDestructuringDeclarationPattern` y `BindDestructuringAssignmentPattern`) saltan los elementos omitidos. `BindExpression` rechaza un hueco que llegue a una expresión con `Array holes are only supported in destructuring patterns`.
- IR y VM: nada. Los patrones se reducen a `BoundIndexExpression(fuente, i)`; los elementos saltados no emiten nada.

## Casos límite

- Un hueco dentro del valor por defecto de un patrón (`const [a = [1, , 2]] = x`, `{ a = [1, , 2] } = o`, `[a = [1, , 2]] = x`, valor por defecto de un parámetro patrón) tiene su diagnóstico del parser descartado junto con los del patrón, y lo informa el binder con `Array holes are only supported in destructuring patterns` en la misma columna; el mismo hueco fuera de un patrón da `Unexpected token: Comma ','`. Ambos son errores; solo cambia el texto. Esto depende de que el binder ligue cada valor por defecto, fijado por las pruebas de los tres casos.
- `[a, , 1] = x` y `const [a, , 1] = x`: `Invalid destructuring ... target`, igual que sin hueco.
- Preexistente, no introducido: `const [a, ...r,] = x` (coma tras el resto) se acepta (también con un hueco antes); JavaScript lo rechaza.
- RT-65: `[, a] = new Set(...)` y desde un generador leen `undefined` igual que `[a, b] = set`; cuando RT-65 pase a desestructuración por iterador, un hueco deberá avanzar el iterador una vez. Las cadenas ya funcionan.

## API pública

Nuevo tipo `OmittedExpressionSyntax` y miembro `SyntaxNodeType.OmittedExpression` (al final del enum). Los recorridos externos sobre `ArrayLiteralExpressionSyntax.Elements` pueden ver ahora ese nodo; los de este repositorio (`ErrorPatternBindings`, `CheckAssignmentTarget`, `Binder.Narrowing`) caen en su rama por defecto.
