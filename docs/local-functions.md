# RT-44: nombres de funciones locales

Una flecha o función anidada (`const g = () => ...`, `function g() {}` dentro de otra función, de un método o de un bloque de módulo) se emitía al bytecode con su nombre de código fuente. Dos funciones que declaraban cada una su propia `g` compartían entonces una sola entrada y la segunda se descartaba en silencio: `f()` y `h()` devolvían 1 aunque `h` devolviera 2, y las capturas de `h` usaban las de `f`. Si una `g` de módulo se declaraba después, el verificador fallaba con «duplicate function name».

## Qué cambia

- Toda función declarada fuera del ámbito global recibe un nombre emitido único `$local_<archivo>@<línea>_<columna>@<nombre>` (`FunctionSymbol.EmitName`). Se deriva de la posición, sin contador, de modo que enlazar dos veces la misma declaración da el mismo nombre. Las funciones de ámbito de módulo conservan su nombre (exportaciones, puntos de entrada, importaciones).
- Se usa en todos los puntos del generador de IR: tabla de funciones, capturas, llamadas, `LoadFunc` y creación de cierres.
- El enlazador multimódulo (RT-05) siempre antepone el módulo a los nombres `$local_`, como a los `$lambda_`, de modo que dos módulos con el mismo archivo y posición no chocan.
- `FunctionNames.DisplayName` devuelve el nombre del código fuente (quita `$module_<m>_` y el prefijo local); lo usa `[function g]`. El perfilador conserva el nombre completo para no mezclar dos `g`.
- El formato de bytecode no cambia (los nombres son cadenas con prefijo de longitud) y la recarga en caliente recompila toda la generación.

## Problemas conocidos (fuera de alcance)

- (RT-57, cerrado) Las sobrecargas de funciones locales funcionan igual que las de módulo: las firmas solo tipan la llamada y todas llegan a la misma implementación. Ver [`logical-overloads.md`](logical-overloads.md).
- (RT-47, cerrado) `ToLinkSafeName` del enlazador ahora es inyectivo: letras, dígitos y `_` se conservan; cualquier otra unidad UTF-16 se escribe `_X<HEX>_` (`a b` -> `a_X20_b`, `sub/x` -> `sub_X2F_x`) y un `_` seguido de `X` se escribe `_X5F_`; el nombre vacío es `_X_`. Los nombres con solo `[A-Za-z0-9_]` sin `_X` no cambian. Queda la unión `$module_<prefijo>_<nombre>`: el módulo `a` con `b_c` y el módulo `a_b` con `c` dan el mismo nombre enlazado cuando ambas funciones están duplicadas en otros módulos; el enlazador lo informa con `Linked function name '$module_a_b_c' is produced by 'b_c' in module 'a' and by 'c' in module 'a_b'; rename one of the functions or modules.` en lugar del error del verificador. Los archivos `*.d.ts` no son módulos ejecutables (`Module 'c.d' not found`), por diseño.
- El nombre de archivo del nombre local es solo informativo; la unicidad viene de línea/columna y del prefijo de módulo.

Pruebas: `tests/TypeSharp.Tests/LocalFunctionNameScopingTests.cs`.
