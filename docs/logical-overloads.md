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

## Tipo de `c ? a : b`

El tipo estático de un condicional es la unión de los tipos de sus dos ramas, reducida como la de `||` y `&&`. No cambia el IR, el bytecode ni la VM.

- Con una rama `any` el resultado es `any`; con una rama `unknown`, `unknown` (`c ? undefined : pick(o, "k")` con `pick(...): unknown` es `unknown`, así que `typeof` lo estrecha después); una rama `never` desaparece.
- Con `undefined` o una unión en cualquiera de las ramas el resultado es la unión reducida de ambas (`c ? undefined : u` con `u: string | number | undefined` es `string | number | undefined`); los tipos numéricos se funden en el más ancho y un literal lo absorbe su tipo base.
- Con `null` en una rama el resultado es la otra rama nullable (`T?`), y `unknown` sigue absorbiendo (`c ? null : u` con `u: unknown` es `unknown`).
- Dos ramas iguales, o una `int64` con una `float64`, dan el mismo resultado que antes (`c ? 1 : 2` es `number`).
- Dos clases numéricas distintas dan la más ancha, con o sin literales (`c ? 0 : n` con `n: number` es `number`, `c ? 0 : 1.5` es `number`), así que no se trunca a 32 bits.
- Dos ramas sin relación dan su unión reducida (`c ? n : s` es `number | string`, `c ? 1 : "a"` es `1 | "a"`, dos clases hermanas o dos tipos de objeto distintos), que `typeof`, `in` e `instanceof` estrechan; `w + 1` con `1 | "a"` se rechaza como en tsc.
- Dos ramas que solo difieren en el literal (`c ? 1 : 0`) dan el tipo de la primera, como antes.
- Dos arreglos o dos objetos de la misma forma que solo difieren en la clase numérica interior (`c ? arr : [9]` con `arr: number[]`, `c ? o : { a: 2 }` con `o: { a: number }`) se unen por dentro: el arreglo o el objeto con la clase más ancha.
- Un subtipo y su supertipo dan el supertipo, como la reducción de tsc (`c ? new B() : a` con `B extends A` y `a: A` es `A`; `c ? o : { a: 2 }` con `o: Opt` e `interface Opt { a: number; b?: number }` es `Opt`, así que `w.b` se resuelve), contando como iguales las clases numéricas (`{ a: int32 }` es un `{ a: number }`); dos clases declaradas se relacionan solo por su declaración.
- Límite: un miembro (`join`, `map`) o un `for...of` sobre la unión de arreglos con elementos sin relación (`c ? [1] : ["x"]`) no compila, ni `w.get()` en `c ? new Box<number>(n) : new Box(1)`, cuyo segundo operando es un `Box` con `T` sin resolver (RT-145).
- Límite: un interfaz con métodos y una clase que lo implementa (o un literal con métodos), `c ? sh : new Sq()` con `sh: Sh`, dan la unión `Sh | Sq` y no su supertipo `Sh`: los métodos de las propiedades de la unión (`w.kind.toUpperCase()`, `w.kind.length`, `w.kind + w.area()`) no compilan, aunque `w.area()` y `w.kind + "x"` sí; anotar `const w: Sh = ...` lo evita (RT-146).
- Límite: tras absorber una rama en la otra, `"b" in w` no devuelve la propiedad de la rama absorbida: `(c ? { a: 1, b: 2 } : rw)` con `rw: { a: number }` es `{ a: number }` y `w.b` dentro de `if ("b" in w)` no compila (RT-147).
- Límite: dos literales de objeto con una propiedad entera y otra `number` (`c ? { n: 0 } : { n: x }`) conservan el ancho `int32` de la primera, y `o.n + 1` con `x = 4294967296` da `1` (RT-137); también a través del tipo absorbido de un condicional: `const x = { a: 1 }; const w = c ? x : rw; w.a = big;` deja `x.a` en `1` (antes error de compilación), y `c ? { a: 1, b: 2 } : { a: big }` conserva `int32` en `a`.
- Límite: un consumo que el motor no resuelve sobre una unión falla al compilar donde antes se tipaba solo la primera rama: `length` de `string | T[]`, `for...of` de una unión, `w instanceof K` con `K` fuera de la unión y una guarda `typeof` que nunca se cumple (`typeof w === "number"` con `w: string | Bs`), que no deja `never`.
- Límite: el motor acepta `"p" in w` con un miembro primitivo, `w[0]` sobre una unión y el uso inválido del retorno de una función sin anotar (su tipo es `any`), que tsc rechaza.
- Límite: un literal de arreglo toma el tipo de su primer elemento, así que `[1, 2, c ? 0 : n]` con `n: number` no compila (`int32` esperado).
- Límite: un condicional de dos literales enteros conserva `int32`, y `(c ? 2147483647 : 1) + 1` da `-2147483648` (RT-137).
- Límite: cuando una rama es un parámetro de tipo sin instanciar (`c ? "" : run(() => "ab")` con `run<T>(f: () => T)`, RT-143), el condicional conserva el tipo de la primera rama en lugar de la unión.
- Límite: una comparación sobre `bigint | number` (`(c ? 5n : n) > 1`) no compila (RT-141).
- Límite: la rama `else` de `Array.isArray(w)` no estrecha `string | number[]`, así que `Array.isArray(w) ? "A" : w.toUpperCase()` y `w.length` sobre ese `w` no compilan (RT-144).
- Límite: con un parámetro de tipo sin instanciar, `c ? 0 : must(big)` y `c ? 0 : run(() => big)` siguen truncando a 32 bits (RT-143).
- Límite: un `T | null` junto a `undefined` no añade `null` a la unión, como en `||`, así que `c ? s : undefined` con `s: string | null` es `string | undefined`.
- Límite: una unión con literales no admite acceso a miembros ni aritmética, como cualquier unión de literales (`c ? "ab" : undefined` no admite `w?.length`, ni `c ? 1 : n` con `n: 2 | 3` admite `w * 2`).
- Límite: `(c ? a : undefined) ?? []` con `a: number[]` es `any[]` y `for...of` lo rechaza, igual que `a ?? []` con `a: number[] | undefined`.
- Límite: `a ?? b` y los elementos de un literal de arreglo siguen eligiendo una sola rama o elemento (`[undefined, 5]` es `undefined[]`).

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
