# RT-44: nombres de funciones locales

Una flecha o función anidada (`const g = () => ...`, `function g() {}` dentro de otra función, de un método o de un bloque de módulo) se emitía al bytecode con su nombre de código fuente. Dos funciones que declaraban cada una su propia `g` compartían entonces una sola entrada y la segunda se descartaba en silencio: `f()` y `h()` devolvían 1 aunque `h` devolviera 2, y las capturas de `h` usaban las de `f`. Si una `g` de módulo se declaraba después, el verificador fallaba con «duplicate function name».

## Qué cambia

- Toda función declarada fuera del ámbito global recibe un nombre emitido único `$local_<archivo>@<línea>_<columna>@<nombre>` (`FunctionSymbol.EmitName`). Se deriva de la posición, sin contador, de modo que enlazar dos veces la misma declaración da el mismo nombre. Las funciones de ámbito de módulo conservan su nombre (exportaciones, puntos de entrada, importaciones).
- Se usa en todos los puntos del generador de IR: tabla de funciones, capturas, llamadas, `LoadFunc` y creación de cierres.
- El enlazador multimódulo (RT-05) siempre antepone el módulo a los nombres `$local_`, como a los `$lambda_`, de modo que dos módulos con el mismo archivo y posición no chocan.
- `FunctionNames.DisplayName` devuelve el nombre del código fuente (quita `$module_<m>_` y el prefijo local); lo usa `[function g]`. El perfilador conserva el nombre completo para no mezclar dos `g`.
- El formato de bytecode no cambia (los nombres son cadenas con prefijo de longitud) y la recarga en caliente recompila toda la generación.

## Problemas conocidos (fuera de alcance)

- Las sobrecargas de funciones locales no despachan (devuelven `undefined`), con y sin este cambio; las globales sí.
- `ToLinkSafeName` del enlazador no es inyectivo: `a b.ts` y `a_b.ts` (o `a.b.ts`) dan el mismo prefijo `$module_...` y fallan con nombre duplicado incluso para una `f` exportada. Ticket aparte.
- El nombre de archivo del nombre local es solo informativo; la unicidad viene de línea/columna y del prefijo de módulo.

Pruebas: `tests/TypeSharp.Tests/LocalFunctionNameScopingTests.cs`.
