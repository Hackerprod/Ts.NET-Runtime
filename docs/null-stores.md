# RT-55 etapa 1: escrituras sobre `null` y `undefined`

Cambios visibles para el código anfitrión y para los programas TypeScript. Pruebas: `NullishStoreTests`, `NestedRecordWriteTests`, `VMTests` (`Null*Write_*`, `NullIndexRead_*`, `UndefinedWrite_*`).

## Comportamiento

Una escritura por punto (`o.x = v`), por índice (`o[k] = v`), compuesta (`o.x += 1`) o con `++` sobre un receptor `null` o `undefined` lanza un `TypeError` de script, como en JavaScript:

- `Cannot set properties of undefined (setting 'x')`
- `Cannot set properties of null (setting 'x')`

La lectura `null[k]` lanza `Cannot read properties of null (reading 'k')`.

El error es un `TypeError` normal del script: `try/catch` lo atrapa, `e instanceof TypeError` es verdadero, `e.name` y `e.message` llevan el texto de V8. Si nadie lo atrapa, el anfitrión recibe `TypeSharpScriptException` con `ScriptClassName == "TypeError"`.

Casos que ahora lanzan: `const n: Record<string, Record<string, number>> = {}; n["q"]["w"] = 1;` (fila interior ausente), `any.missing.x = 1`, `let o: any = undefined; o.x = 1`.

## Antes

- Sobre `undefined` la escritura era un no-op silencioso (el programa seguía y el dato se perdía).
- Sobre `null` (`o.x = 1`, `o["x"] = 1`, `o.x++`) y la lectura `null[k]` lanzaban `InvalidOperationException("Cannot index a null value")` del anfitrión, que ningún `try/catch` del script podía atrapar. Ahora es el `TypeError` de arriba; el anfitrión ve `TypeSharpScriptException` en lugar de `InvalidOperationException`.

## Sin cambios

- Lecturas de miembros de `null`/`undefined` (`n.x`, `n["x"]` sobre `undefined`, `n.a.b`): siguen dando `null` (etapa 3, con opción).
- `delete` sobre un receptor nulo y llamadas `o.f()` sobre `null`/`undefined` (`Function 'f' not found for receiver ...`): etapa 2.
- Desestructurar una fuente `null`/`undefined`: etapa 3.
- Cadenas opcionales (`n?.a`), `??`, `??=`, `== null`: no pasan por el almacén y no cambian. Para escribir en una fila ausente se inicializa antes: `n["q"] ??= {}; n["q"]["w"] = 1`.
- Escrituras sobre objetos, arreglos, mapas, JSON analizado y demás receptores válidos, y el viaje de ida y vuelta de `JSON.parse`/`JSON.stringify`.
- Los receptores no nulos y no objeto (números, cadenas, booleanos) conservan su no-op silencioso actual.

No hay opción de configuración ni variable de entorno en esta etapa: el cambio es incondicional. Las opciones de las etapas 2 y 3 irán en `RuntimeOptions`/contexto de ejecución.
