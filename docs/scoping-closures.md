# RT-50, RT-48, RT-49: ámbitos, bucles `for (let)` y variables con flechas

## RT-50: almacenamiento por símbolo

El generador de IR indexaba locales y cajas de captura por nombre, así que cualquier sombreado compartía hueco: `let x = 0; { let x = 5 } return x` devolvía 5, un `for (let i)` anidado con otro `i` terminaba el bucle externo y un parámetro `x` pisado por un `let x` de bloque leía el valor del bloque. Ahora `_localMap` y `_boxSlots` usan la identidad del `LocalSymbol`/`ParameterSymbol` (el receptor `this` conserva su clave por nombre porque las flechas lo resuelven así). Cada declaración sombreada recibe su propio hueco; el formato de bytecode no cambia. Un parámetro de `catch` capturado por una flecha ahora se guarda en caja (antes fallaba con «has no box»).

## RT-48: enlace por iteración en `for (let ...;;)`

Una variable `let` de la cabecera capturada por una flecha obtiene una caja nueva por iteración (CreatePerIterationEnvironment): se copia tras el inicializador y al inicio del bloque del iterador, antes de la actualización. `continue` y `continue etiqueta` pasan por ese bloque; `break` no. No se copian `var`, `const`, variables sin capturar ni `let` globales de módulo, de modo que un bucle sin capturas genera el mismo bytecode que antes. Las cabeceras con desestructuración propagan ahora `IsLet`. Sin cambio: `for...of`, `for...in`, `while` y `do` ya creaban la caja por ejecución de su declaración.

## RT-49: `let f = () => ...` es una variable

Solo `const f = () => ...` se enlaza como función estática (llamada directa). Un `let` es una variable con un cierre, de modo que `let f = () => -1; f = () => 5; f()` devuelve 5 (con anotación, parámetros, dentro de `if`/bucles, capturada, pasada como callback, a nivel de módulo).

El nombre está en ámbito dentro de su propio inicializador: el símbolo se declara antes de enlazar la flecha (tipo tomado de la firma o de la anotación) y se completa después. Así `let fact = (n: number): number => n <= 1 ? 1 : n * fact(n - 1)` recurre, dos `let` pueden llamarse entre sí o a uno declarado más abajo (en un bloque o a nivel de módulo; se resuelve al llamar), y también funcionan flechas `async`, dentro de generadores, anidadas en otros cierres y la reasignación de la variable recursiva. Un literal de objeto o de array que contiene funciones (`const o = { f: n => o.f(n - 1) }`) también ve su propia variable. En el IR, una variable capturada crea su caja antes de evaluar el inicializador, y las flechas `let` capturadas reciben la caja al entrar en el bloque.

## Exportaciones `export let f = () => ...`

El anfitrión invoca por nombre (`InvokeAsync("app", "f")`). Como `f` es una variable, el módulo emite además una función de entrada con el mismo nombre que carga el valor ACTUAL de la variable y lo llama, de modo que tras reasignar `f` el anfitrión llama a la nueva. No se emite con parámetros rest ni si ya existe una función con ese nombre.

## Límites conocidos

- Llamar a un `let` con flecha antes de ejecutar su inicializador (`first(); let first = () => 1;`), pasarlo como valor o devolución de llamada (`arr.map(f)`) o leerlo desde una función declarada anterior al `let` lanza un `ReferenceError` capturable («Cannot access 'f' before initialization», RT-58); en un bucle ya no se ve el cierre de la vuelta anterior. Límites (`new f()`, `f ??= ...`, `typeof f`, `const`/clases) en [`tdz-let-arrows.md`](tdz-let-arrows.md).
- La referencia anticipada a un literal de objeto (no flecha) declarado más abajo sigue sin resolverse; solo se ve a sí mismo.
- `for...of` sobre generadores es perezoso desde RT-52: ver [`lazy-for-of.md`](lazy-for-of.md). `var` (con elevación dentro de funciones) y la coma en cabeceras `for` (`i++, j--`) funcionan desde RT-51: ver [`var-and-comma.md`](var-and-comma.md); `return a, b` y `throw a, b` siguen sin soporte. `return`, `break` y `continue` que salen de un `try` ejecutan su `finally` y quitan el manejador desde RT-73: ver [`try-finally-exits.md`](try-finally-exits.md). Una flecha de la cabecera que capture otra variable de la cabecera (`for (let i = 0, f = () => i;;)`) se resuelve al usarla, no al declararla.

Pruebas: `LocalSlotShadowingTests.cs`, `PerIterationBindingTests.cs`, `ReassignedFunctionVariableTests.cs`, `TdzTests.cs`.
