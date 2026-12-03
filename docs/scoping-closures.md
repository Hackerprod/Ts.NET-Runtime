# Ámbitos, bucles `for (let)` y variables con flechas

## Almacenamiento por símbolo

El generador de IR indexa locales y cajas de captura por la identidad del `LocalSymbol`/`ParameterSymbol` (`_localMap` y `_boxSlots`), no por nombre, así que el sombreado no comparte hueco: `let x = 0; { let x = 5 } return x` devuelve 0, un `for (let i)` anidado con otro `i` no afecta al externo y un parámetro `x` no lo pisa un `let x` de bloque. El receptor `this` conserva su clave por nombre porque las flechas lo resuelven así. Un parámetro de `catch` capturado por una flecha se guarda en caja.

## Enlace por iteración en `for (let ...;;)`

Una variable `let` de la cabecera capturada por una flecha obtiene una caja nueva por iteración (`0,1,2`, no `3,3,3`): se copia tras el inicializador y al inicio del bloque del iterador, antes de la actualización. `continue` y `continue etiqueta` pasan por ese bloque; `break` no. No se copian `var`, `const`, variables sin capturar ni `let` globales de módulo, de modo que un bucle sin capturas genera el mismo bytecode. Las cabeceras con desestructuración también lo hacen. `for...of`, `for...in`, `while` y `do` crean la caja por ejecución de su declaración.

## `let f = () => ...` es una variable

Solo `const f = () => ...` se enlaza como función estática (llamada directa). Un `let` es una variable con un cierre, de modo que `let f = () => -1; f = () => 5; f()` devuelve 5 (con anotación, parámetros, dentro de `if`/bucles, capturada, pasada como callback, a nivel de módulo).

El nombre está en ámbito dentro de su propio inicializador: el símbolo se declara antes de enlazar la flecha (tipo tomado de la firma o de la anotación) y se completa después. Así `let fact = (n: number): number => n <= 1 ? 1 : n * fact(n - 1)` recurre, dos `let` pueden llamarse entre sí o a uno declarado más abajo (en un bloque o a nivel de módulo; se resuelve al llamar), y funcionan flechas `async`, dentro de generadores, anidadas en otros cierres y la reasignación de la variable recursiva. Un literal de objeto o de array que contiene funciones (`const o = { f: n => o.f(n - 1) }`) también ve su propia variable. En el IR, una variable capturada crea su caja antes de evaluar el inicializador, y las flechas `let` capturadas reciben la caja al entrar en el bloque.

## Exportaciones `export let f = () => ...`

El anfitrión invoca por nombre (`InvokeAsync("app", "f")`). Como `f` es una variable, el módulo emite además una función de entrada con el mismo nombre que carga el valor ACTUAL de la variable y lo llama, de modo que tras reasignar `f` el anfitrión llama a la nueva. No se emite con parámetros rest ni si ya existe una función con ese nombre.

## Límites

- Leer un `let` con flecha antes de su inicializador lanza `ReferenceError`; los límites están en [`tdz-let-arrows.md`](tdz-let-arrows.md).
- La referencia anticipada a un literal de objeto (no flecha) declarado más abajo no se resuelve; solo se ve a sí mismo.
- Una flecha de la cabecera que capture otra variable de la cabecera (`for (let i = 0, f = () => i;;)`) se resuelve al usarla, no al declararla.
- Otras construcciones relacionadas: [`lazy-for-of.md`](lazy-for-of.md), [`var-and-comma.md`](var-and-comma.md) y [`try-finally-exits.md`](try-finally-exits.md).
