# RT-53, RT-46 y RT-57: `||`/`&&` con tipo de operando y sobrecargas locales

Cambios visibles para el código anfitrión y para los programas TypeScript. Pruebas: `LogicalOperandTypeTests`, `LogicalAssignmentTests`, `OverloadTests`, `ModuleLinkNameTests`.

## RT-53: tipo de `a || b` y `a && b`

En ejecución `||` y `&&` siempre devolvieron un operando (`0 || 5` es `5`, `"" || "x"` es `"x"`, `3 && 0` es `0`). Solo el tipo estático decía `bool`, y por eso `return a || 5` con `a: number` daba `Cannot return 'bool' from function returning 'number'`. No cambia el IR, el bytecode ni la VM.

- `A || B` tiene el tipo `Truthy(A) | B`; `A && B` tiene el tipo `Falsy(A) | B`. Con un operando `any` el resultado es `any`; con `unknown`, `unknown`.
- `Truthy(T)`: quita `null`, `undefined`, `void`, `never` y los literales falsos (`false`, `""`, `0`, `0n`, `NaN`); `boolean` pasa a `true`; los demás tipos se conservan.
- `Falsy(T)`: conserva `null`, `undefined`, `void`; `T?` aporta `null`; `boolean` pasa a `false`, `string` a `""`; los números, `bigint` y los enums conservan su tipo declarado (no hay tipo literal `0`); los objetos, arreglos, funciones y clases siempre son verdaderos y desaparecen.
- La unión se reduce: los tipos numéricos se funden en el más ancho (`int32 || float64` es `float64`, `number || 5` es `number`); un literal lo absorbe su tipo base; `x || []` conserva el arreglo concreto de `x`; `T | null` queda como `T?`.
- Un operando literal fresco se ensancha a su tipo base como en `c ? 1 : 2` (`c && 1 || 2` es `number`, `c && 'on' || 'off'` es `string`). Una constante con tipo literal declarado conserva su literal.
- Un `T?` junto a `undefined` no añade un `null` (`o && o.s` con `o: O | undefined` y `s?: string` es `string | undefined`).
- Los mensajes escriben la cadena vacía como `""` (antes `'''`).
- `||=` y `&&=` valen sobre `boolean`, `number`, `string`, miembros e índices. Un destino con efectos sigue siendo error de compilación (`must not contain calls...`).

### Cambios visibles

- Programas que dependían de que el resultado fuese `bool`: `const ok: boolean = str && str.length > 0` ya es error (`'' | boolean`), como en tsc. `bool && bool` y `bool || bool` siguen siendo `bool`.
- `if (u && v)`, `while (u || v)`, `(u && v) ? a : b` con `int32`/`float64` se aceptan como antes (la validación de condiciones exime a la propia expresión lógica). Pero `const both = u && v; if (both)` con `int32`/`float64` falla con `Condition has type 'int32', expected 'bool'`, igual que `if (u)`: los primitivos estrictos no se prueban por veracidad.
- `0n || 5` y `bigint || 5n` compilan (antes `Operator '||' cannot be applied`).
- `IsCompatibleWith` sigue siendo permisivo en ambos sentidos: `const n: number = flag && 5` aún compila (tsc lo rechaza). No es parte de este cambio.

### Límites documentados

- Ni `x = x || d` ni `x ||= d` estrechan el tipo de `x` después (`let x: number | null = null; x ||= 3; x + 1` sigue fallando); es RT-10. Con arreglos usar `(a ||= [4]).length`.
- La aritmética sobre una unión de literales (`1 | 2`) no existe en el motor (ya fallaba en la base); por eso los literales frescos se ensanchan.
- Un literal fresco solo se mantiene como literal si el tipo esperado tiene miembros literales.

## RT-46: tipo esperado a través de `||`, `&&`, `??` y en argumentos

El tipo esperado llega a un literal fresco (arreglo u objeto) en el lado derecho de `||`, `&&` y `??`, también cuando el lado izquierdo estrecha (`x || [1, 2]` con `x: number[] | null`), y a `||=`, `&&=` y `??=` (`a ||= [4]` con `a: number[] | null`). En posición de argumento el tipo del parámetro llega a `a || [1, 2, 3]`, `a && [1, 2]`, `a ?? [..]` y `c ? [1] : [2, 3]` (antes `Argument 1: cannot assign 'number[] | int32[]'`). Los arreglos siguen siendo invariantes: una variable `int32[]` no se acepta como `number[]`, y `string[] = [1]` sigue fallando. `g(a && [1, 2])` con `g(x: number[])` sigue siendo error porque `null` no es `number[]` (como en tsc).
