# Índices de arrays y literales con tipo esperado

## Literales de array con el tipo declarado

`class M { v: number[] = [1, 2] }` compila: el tipo esperado llega al literal nuevo (que sin él sería `int32[]`; los arrays son invariantes) en estos sitios:

- inicializadores de campo (instancia, `static`, `readonly`) y valores por defecto de parámetros (también `constructor(public v: number[] = [1, 2])`);
- asignaciones `=` (`this.v = [1, 2]`, `m.v = [..]`, `a = [..]`), incluidas las ramas de `c ? [..] : [..]` y el lado derecho de `??`;
- uniones de arrays (`number[] | string[]`): se elige el miembro cuyos elementos admiten los del literal; `[1, 'a']` es un error;
- `number[][]`, `number[] | null` y clases genéricas.

No hay ensanchamiento `int32[]` a `number[]`: un array con nombre no es asignable (`const a = [1, 2]; const b: number[] = a` es un error), porque la aritmética `int32` se especializa. Solo el literal fresco, que no tiene otros alias, toma el tipo esperado; `string[] = [1]` es error. En las asignaciones el tipo esperado se aplica solo si el valor es un literal de array u objeto (o una rama de `?:` o `??` que lo sea); las flechas no reciben tipado contextual nuevo. Los valores por defecto de desestructuración (la variable es `any`), `Record` como valor de campo con literal de objeto y `x || [..]` (el binder lo tipa como bool, así que la rama `||` no aplica el tipo esperado) quedan fuera.

## Conversión de índice como en JS

`JsArrayIndex.TryGet` (VM, `ArrayIndex.cs`) decide si una clave es índice: entero, finito, `0 <= i <= int.MaxValue - 1` (`-0` es 0), o su cadena canónica (`"1"`, no `"01"` ni `" 1"`). Los helpers numéricos de `at`, `slice`, `indexOf` y similares siguen su propia regla (NaN a 0).

| operación | clave que no es índice (`a[NaN]`, `a[1.5]`, `a[-1]`, `a[true]`, `a[2**32]`, `a[objeto]`) |
| --- | --- |
| lectura | `undefined`; si es una cadena, se busca como miembro (`a["length"]` es 3) |
| escritura | `TypeError` capturable «Cannot set non-index property» (incluye `"length"` y negativos) |
| escritura con hueco enorme | `RangeError` si el índice supera la longitud en más de 4 194 304 (`a[1e8] = 1` no reserva 100 millones de huecos) |

Cadenas y `Uint8Array` conservan su comportamiento. Con un receptor tipado como `number[]`, la clave de tipo cadena es un error de compilación («Index must be numeric»); la ruta con cadena es para valores `any`.

Límites: el índice máximo es `int.MaxValue - 1` y no `2^32 - 2`, por el almacenamiento; el límite de huecos se aplica por escritura, no en total, así que un bucle de escrituras dispersas puede alcanzar muchos más huecos.
