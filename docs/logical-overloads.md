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
- Un interfaz con métodos y una clase que lo implementa (`c ? sh : new Sq()` con `sh: Sh`) dan el interfaz `Sh`, y un `Set<any>` o `Map<any, any>` (`new Set()` sin argumento de tipo, RT-86) lo absorbe la misma colección con otros argumentos, así que `w.kind.toUpperCase()`, `w.kind + w.area()` y `w.add(1)` compilan.
- Límite: esa absorción pierde la clase, así que `w instanceof Sq ? w.side : w.kind` tras `sh ?? new Sq()` o `c ? sh : new Sq()` no compila (`No member 'side' on type 'Sh'`), tampoco `"age" in w` con una rama absorbida (RT-147), y un literal de objeto con un miembro flecha junto a un interfaz con métodos (`c ? hd : { name: "d", run: (x) => "r" }`) sigue siendo una unión con `Object` y `w.run(1)` no compila (con `??` y un interfaz a la izquierda el literal recibe el tipo del interfaz y sí compila); la causa de fondo es que el acceso a miembros de una unión tipa como `any` los campos de clase sin anotar (RT-146).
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
- Límite: los elementos de un literal de arreglo siguen eligiendo un solo elemento (`[undefined, 5]` es `undefined[]`).

## Tipo de `a ?? b`

El resultado es la parte no nula de `a` unida con `b` por la misma regla que `c ? a : b` (sección anterior): `value ?? 0` con `value: number | undefined` es `number` y `String((value ?? 0) + 1)` con `4294967296` da `4294967297`. No cambia el IR ni la VM, solo el tipo estático; cambia la imagen de los módulos que dependían del tipo erróneo (en `GC/570`, `modules/Match` y `modules/shared/profileStats`, una función cada uno).

- Si `a` no puede ser nulo (`number`, `string`, un arreglo) el resultado es el tipo de `a`, como en tsc; con `a` `any` o con `b` `any` (si `a` puede ser nulo) es `any`.
- Se quitan `null`, `undefined`, `void` y `never` de `a`; con `unknown` a la izquierda el resultado es `unknown` (tsc: `{}`), así que `typeof` lo estrecha pero `(u ?? "d").toString()` no compila; `null ?? 5` es `5`, `a ?? fail()` es el tipo de `a`.
- Un literal fresco de la derecha se ensancha (`x ?? 0` es `number`, `x ?? "d"` es `string`); un literal declarado (`lit(): "a" | "b"`) conserva el literal, como en `||` y `&&`.
- Sin tipo esperado, el literal fresco de arreglo u objeto de la derecha recibe como tipo esperado la parte no nula de `a` si encaja (`o ?? { a: [4294967296] }` con `o: { a: number[]; b?: string } | undefined` es el tipo de `o`; `a ?? []` con `a: number[] | undefined` es `number[]`); un literal que no encaja (`a ?? ["x"]` con `a: number[]`), uno con `...spread` o clave calculada, o uno junto a `bigint | undefined` se tipa solo y se une después: `number[] | string[]`.
- Si `b` es un parámetro de tipo sin instanciar (`a ?? run(() => "ab")`, RT-143) el resultado es la parte no nula de `a`; si es un parámetro declarado por la función o la clase que se está compilando (`a ?? d` con `d: T`) es la unión `number | T`, y `typeof r === "number"` la estrecha a `number` (el parámetro queda solo en la rama contraria) cuando los miembros que coinciden son `number` (`number | T`) o `string`; con un miembro entero o literal (`0 | T`, `1 | T`, `int32 | T`, un enum) no se estrecha y la unión se queda como estaba: un valor que pasa `typeof x === "number"` puede ser el `0` pero también cualquier `double` que lleve `T` (tsc: `0 | (T & number)`), y tiparlo como el literal `0` elegiría la comparación y la aritmética de 32 bits sobre un valor que no cabe (`x === 0` con `0.5` y `4294967296` daría `true`, `x * 100000` daría `0`). Sin estrechar se usan las rutas dinámicas, que dan el resultado de node; la aritmética sobre esa unión (`x + 1`, `x * 100000` con `x: 1 | T`) sigue sin compilar, como antes, en lugar de truncar en silencio (RT-143). Tras `typeof x !== "number"` sobre `number | T` (o `string | T`, `boolean | T`, `T[]`...) el resto es `T` desnudo y su veracidad no compila: `if (x)` y `x ? a : b` fallan con `Condition has type 'T', expected 'bool'`, igual que con un parámetro `x: T` (antes del cambio compilaba porque `x` seguía siendo `number | T`); `!x`, `x === undefined`, `x ?? d` y `String(x)` sí compilan (RT-143).
- `x ??= v` comprueba que `v` quepa en el tipo de `x` (`w ??= null` con `w: number | undefined` es error, como en tsc).
- Límite: `x ??= d`, `x = x ?? d` y `x ||= d` no estrechan `x` después (`let x = a; x ??= 0; x + 1` no compila con `a: number | undefined`) (RT-150).
- Límite: una guarda `typeof w === "number"` que nunca se cumple (`w: string | number[]`) no deja `never`, así que `w + 1` dentro de ella no compila, y ahora se alcanza por `??` donde antes el tipo erróneo la hacía compilar (RT-148).
- Límite: un literal de objeto con un método (corto o flecha) junto a una clase con métodos sigue siendo la unión (RT-146): `a ?? { legs: 3, walk() { return "x"; } }` con `a: Man` (clase con `legs` y `walk()`) es la unión, y una operación aritmética o de comparación sobre una propiedad numérica de la unión (`w.legs * 2`, `w.legs > 2`, `w.legs + w.walk()`, `w.walk() + w.legs`) falla con `Operator '*' cannot be applied to types 'any | int32' and '2'` o `Unsupported binary operator 'Plus' for operand type 'any | int32'` (`'void'` en `w.walk() + w.legs`); `w.walk()`, `String(w.legs)` y `w.legs` solos sí compilan.
- Límite: un inicializador de parámetro por defecto que lee un parámetro anterior (`function mk(a?: number, b = a ?? 5)`) devuelve `undefined`, con o sin `??` (RT-152); no depende de este cambio.
- Límite: `a ?? [s]` y `a ?? { x: s }` con un miembro no literal de otro tipo que el de `a` (`s: string`, `a: number[]`) no compilan (`Array element 1 has type ...`, `Property 'x': cannot assign ...`); tsc da la unión (RT-151); lo mismo ocurre con un literal de arreglo cuyo primer elemento tiene otro tipo.
- Límite: `unknown ?? x` (`unknown ?? []`, `u ?? "d"`) seguido de `Array.isArray(w)` no compila (el motor no estrecha `unknown` con `Array.isArray`, RT-144), y dos colecciones sin relación (`Set<string> | undefined ?? new Set<number>()`) son una unión sin `size` (RT-145); `Set<number> | undefined ?? new Set<any>()` pierde el `any` y rechaza `w.add("s")` (RT-86).
- Límite: las fuentes `int32` (`a?.length`, `s?.indexOf(x)`, `charCodeAt`, `Map.get` de enteros) con un literal entero a la derecha siguen siendo `int32`, y `(a?.length ?? 0) + 2147483647 + 2147483647` da la vuelta sin error, como antes del cambio (RT-137); la aritmética de elementos `int64` da la vuelta más allá de `int64` sin error (`a ?? [...A, 4294967296]` y luego `.map(v => v * 4294967296)` da `0`, también con `c ? a : [...A, 4294967296]`, RT-137).
- Límite: el resultado de `any ?? []` es `any` y su aritmética no coerce (RT-77), y un arreglo, objeto o función en `"k" + w` o una plantilla imprime un nombre de tipo (RT-96).
- Límite: `b && v` deja `false | number` y `o || { n: 1 }` con `o: O | undefined` no se reduce por subtipo ni por forma: `||` y `&&` no comparten esta regla (RT-149).
- Límite: `a ?? b` con un parámetro de tipo sin instanciar que se llama igual que uno declarado por la función en curso se trata como el declarado (resultado `core | T`, que falla al compilar y no da un resultado silencioso); el condicional `c ? b : a` con `a: T` declarado y `b: number` conserva la rama `b` (RT-143).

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
