# Nombres de funciones locales

Una flecha o función anidada (`const g = () => ...`, `function g() {}` dentro de otra función, de un método o de un bloque de módulo) puede repetir su nombre en funciones distintas sin que se confundan: cada una tiene su propio cuerpo y sus propias capturas.

## Cómo funciona

- Toda función declarada fuera del ámbito global recibe un nombre emitido único `$local_<archivo>@<línea>_<columna>@<nombre>` (`FunctionSymbol.EmitName`). Se deriva de la posición, sin contador, de modo que enlazar dos veces la misma declaración da el mismo nombre. Las funciones de ámbito de módulo conservan su nombre (exportaciones, puntos de entrada, importaciones).
- Se usa en todos los puntos del generador de IR: tabla de funciones, capturas, llamadas, `LoadFunc` y creación de cierres.
- El enlazador multimódulo siempre antepone el módulo a los nombres `$local_`, como a los `$lambda_`, de modo que dos módulos con el mismo archivo y posición no chocan.
- `FunctionNames.DisplayName` devuelve el nombre del código fuente (quita `$module_<m>_` y el prefijo local); lo usa `[function g]`. El perfilador conserva el nombre completo para no mezclar dos `g`.
- El formato de bytecode no cambia y la recarga en caliente recompila toda la generación.

## Sobrecargas y nombres enlazados

- Las sobrecargas de funciones locales funcionan como las de módulo: las firmas solo tipan la llamada y todas llegan a la misma implementación. Ver [`logical-overloads.md`](logical-overloads.md).
- `ToLinkSafeName` del enlazador es inyectivo: letras, dígitos y `_` se conservan; cualquier otra unidad UTF-16 se escribe `_X<HEX>_` (`a b` -> `a_X20_b`, `sub/x` -> `sub_X2F_x`), un `_` seguido de `X` se escribe `_X5F_` y el nombre vacío es `_X_`. Los módulos cuyos nombres solo difieren en la puntuación (`a b.ts` y `a_b.ts`) se enlazan por separado.
- Límite: la unión `$module_<prefijo>_<nombre>` aún puede coincidir (módulo `a` con `b_c` y módulo `a_b` con `c`); el enlazador lo informa con un error que nombra ambos módulos y funciones.
- Los archivos `*.d.ts` no son módulos ejecutables (`Module 'c.d' not found`).
- El nombre de archivo dentro del nombre local es informativo; la unicidad viene de línea/columna y del prefijo de módulo.
