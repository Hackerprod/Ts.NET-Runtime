# RT-45 y RT-46: índices de arrays y literales con tipo esperado

## RT-46: literales de array con el tipo declarado

`class M { v: number[] = [1, 2] }` fallaba con «cannot assign int32[] to number[]»: el literal se tipaba solo (`int32[]`) y los arrays son invariantes. Ahora el tipo esperado llega al literal nuevo en estos sitios:

- inicializadores de campo (instancia, `static`, `readonly`) y valores por defecto de parámetros (también `constructor(public v: number[] = [1, 2])`);
- asignaciones `=` (`this.v = [1, 2]`, `m.v = [..]`, `a = [..]`), incluidas las ramas de `c ? [..] : [..]` y el lado derecho de `??` y `||`;
- uniones de arrays (`number[] | string[]`): se elige el miembro cuyos elementos admiten los del literal; `[1, 'a']` sigue siendo un error;
- `number[][]`, `number[] | null` y clases genéricas.

No hay ensanchamiento `int32[]` a `number[]`: un array con nombre sigue sin ser asignable (`const a = [1, 2]; const b: number[] = a` es un error). Solo cambia el literal fresco, que no tiene otros alias; ensanchar sería inseguro porque la aritmética `int32` se especializa. `string[] = [1]` sigue dando error. En las asignaciones el tipo esperado se aplica solo si el valor es un literal de array u objeto (o una rama de `?:`, `??`, `||` que lo sea); las flechas no reciben tipado contextual nuevo.

Sin cambio: los valores por defecto de desestructuración (la variable es `any`), `Record` como valor de campo con literal de objeto, y `const b: number[] = a` con variable.

## RT-45: conversión de índice como en JS

Antes `a[NaN]`, `a[1.5]`, `a["x"]`, `a[true]`, `a[2**32]` leían `a[0]` o `a[1]` (conversión saturante a `int32`) y las escrituras equivalentes pisaban elementos. Ahora `JsArrayIndex.TryGet` (VM, `ArrayIndex.cs`) decide si una clave es índice: entero, finito, `0 <= i <= int.MaxValue - 1` (`-0` es 0), o su cadena canónica (`"1"`, no `"01"` ni `" 1"`). Los helpers numéricos de `at`, `slice`, `indexOf` y similares no cambian (NaN a 0 es la regla allí).

| operación | clave que no es índice |
| --- | --- |
| lectura | `undefined`; si es una cadena, se busca como miembro (`a["length"]` es 3) |
| escritura | `TypeError` capturable «Cannot set non-index property» (incluye `"length"` y negativos) |
| escritura con hueco enorme | `RangeError` si el índice supera la longitud en más de 4 194 304 (`a[1e8] = 1` ya no reserva 100 millones de huecos) |

Cadenas y `Uint8Array` conservan su comportamiento. Con un receptor tipado como `number[]`, la clave de tipo cadena sigue siendo un error de compilación («Index must be numeric»); la ruta con cadena es para valores `any`.

Notas: `a[objeto]` ahora lee `undefined` (antes leía `a[0]`). El índice máximo es `int.MaxValue - 1` y no `2^32 - 2`, por el almacenamiento.

Pruebas: `tests/TypeSharp.Tests/ArrayLiteralExpectedTypeTests.cs`, `tests/TypeSharp.Tests/ArrayIndexSemanticsTests.cs`.

Nota: el límite de escritura (RangeError si una escritura deja más de 2^22 huecos) se aplica por escritura, no en total; un bucle de escrituras dispersas puede alcanzar muchos más huecos. Ticket aparte: tipado de `x || [..]` en el binder (hoy lo tipa como bool, así que la rama `||` de RT-46 no tiene efecto).
