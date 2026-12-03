# `||`/`&&` con tipo de operando, sobrecargas locales y nombres de enlace

## Tipo de `a || b` y `a && b`

En ejecución `||` y `&&` devuelven un operando (`0 || 5` es `5`, `"" || "x"` es `"x"`, `3 && 0` es `0`); el tipo estático lo refleja (`return a || 5` con `a: number` es válido). No cambia el IR, el bytecode ni la VM.

- `A || B` tiene el tipo `Truthy(A) | B`; `A && B` tiene el tipo `Falsy(A) | B`. Con un operando `any` el resultado es `any`; con `unknown`, `unknown`.
- `Truthy(T)`: quita `null`, `undefined`, `void`, `never` y los literales falsos (`false`, `""`, `0`, `0n`, `NaN`); `boolean` pasa a `true`; los demás tipos se conservan.
- `Falsy(T)`: conserva `null`, `undefined`, `void`; `T?` aporta `null`; `boolean` pasa a `false`, `string` a `""`; los números, `bigint` y los enums conservan su tipo declarado (no hay tipo literal `0`); los objetos, arreglos, funciones y clases siempre son verdaderos y desaparecen.
- La unión se reduce: los tipos numéricos se funden en el más ancho (`int32 || float64` es `float64`, `number || 5` es `number`); un literal lo absorbe su tipo base; `x || []` conserva el arreglo concreto de `x`; `T | null` queda como `T?`.
- Un operando literal fresco se ensancha a su tipo base como en `c ? 1 : 2` (`c && 1 || 2` es `number`, `c && 'on' || 'off'` es `string`). Una constante con tipo literal declarado conserva su literal. Un literal fresco solo se mantiene como literal si el tipo esperado tiene miembros literales.
- Un `T?` junto a `undefined` no añade un `null` (`o && o.s` con `o: O | undefined` y `s?: string` es `string | undefined`).
- Los mensajes escriben la cadena vacía como `""`.
- `||=` y `&&=` valen sobre `boolean`, `number`, `string`, miembros e índices. Un destino con efectos es error de compilación (`must not contain calls...`).

Consecuencias:

- `const ok: boolean = str && str.length > 0` es error (`'' | boolean`), como en tsc. `bool && bool` y `bool || bool` son `bool`.
- `if (u && v)`, `while (u || v)`, `(u && v) ? a : b` con `int32`/`float64` se aceptan (la validación de condiciones exime a la propia expresión lógica). `const both = u && v; if (both)` con `int32`/`float64` falla con `Condition has type 'int32', expected 'bool'`, igual que `if (u)`: los primitivos estrictos no se prueban por veracidad.
- `0n || 5` y `bigint || 5n` compilan.

Límites:

- `IsCompatibleWith` es permisivo en ambos sentidos: `const n: number = flag && 5` compila (tsc lo rechaza).
- Ni `x = x || d` ni `x ||= d` estrechan el tipo de `x` después (`let x: number | null = null; x ||= 3; x + 1` falla). Con arreglos use `(a ||= [4]).length`.
- La aritmética sobre una unión de literales (`1 | 2`) no existe en el motor; por eso los literales frescos se ensanchan.

## Tipo esperado a través de `||`, `&&`, `??` y en argumentos

El tipo esperado llega a un literal fresco (arreglo u objeto) en el lado derecho de `||`, `&&` y `??`, también cuando el lado izquierdo estrecha (`x || [1, 2]` con `x: number[] | null`), y a `||=`, `&&=` y `??=` (`a ||= [4]` con `a: number[] | null`). En posición de argumento el tipo del parámetro llega a `a || [1, 2, 3]`, `a && [1, 2]`, `a ?? [..]` y `c ? [1] : [2, 3]`. Los arreglos son invariantes: una variable `int32[]` no se acepta como `number[]`, y `string[] = [1]` falla. `g(a && [1, 2])` con `g(x: number[])` es error porque `null` no es `number[]` (como en tsc). El tipo esperado atraviesa además uniones y parámetros opcionales y llega a los argumentos de `new`; ver [`union-expected-types.md`](union-expected-types.md).

## Sobrecargas locales y diagnósticos

Las sobrecargas son firmas de TypeScript más una sola implementación: las firmas solo tipan la llamada y toda llamada llega a la misma implementación (no hay despacho en ejecución; la implementación decide con `typeof`, etc.). Esto vale para las de módulo y para las de un bloque (dentro de una función, `if`, `switch`, flecha o método): una firma local es solo una declaración izada.

- `Function implementation is missing or not immediately following the declaration` (TS2391): un nombre con firmas y sin implementación en el mismo ámbito (módulo, bloque o `switch`); se informa en la última firma. No se exige adyacencia.
- `Duplicate function implementation 'f'` (TS2393): dos cuerpos con el mismo nombre en un ámbito (tsc también lo rechaza); un nombre igual en otro bloque o función no cuenta.
- Una firma con inicializador (`function f(x: number = 1): number;`) se acepta.
- Límite: las sobrecargas de métodos (`a.m(2)` se tipa con la implementación) y de constructores (`constructor(a: number);` no se analiza) no están soportadas.

## Nombres de enlace inyectivos

`ToLinkSafeName` (prefijo `$module_<m>_` de las funciones duplicadas y de los prefijos de tagged template, typed-dot y `Uint8Array`) escribe `_X<HEX>_` para cualquier unidad UTF-16 que no sea letra, dígito o `_`, y `_X5F_` para un `_` seguido de `X`; el nombre vacío es `_X_`. Los nombres con solo `[A-Za-z0-9_]` sin `_X` no cambian (`left`, `a_b`, `modules_Auth`); los que llevan `/`, espacio, `-` o `.` sí (`sub/x` -> `sub_X2F_x`). Las imágenes serializadas conservan sus nombres. Límite: `$module_<prefijo>_<nombre>` puede coincidir entre `a`+`b_c` y `a_b`+`c`; `CreateLinkedModule` lanza `InvalidOperationException` (`Linked function name '$module_a_b_c' is produced by 'b_c' in module 'a' and by 'c' in module 'a_b'; rename one of the functions or modules.`). Los `*.d.ts` no son módulos ejecutables. `IRGenerator.ToSafeName` (nombre de la función de inicialización) no cambia.
