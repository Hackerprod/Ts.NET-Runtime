# RT-54: límites de `Error` (toString, instanceof genérico, clases homónimas)

Sin cambio de bytecode ni de versión de imagen. Los cambios visibles son programas que antes fallaban y ahora funcionan, y un diagnóstico que pasa de la primera invocación a `BuildAsync`.

## `e.toString()`

`Error` y todas sus subclases (`TypeError`, `RangeError`, clases de usuario) tienen `toString()`: `"Error: x"`, `"TypeError: x"`, `"FF: q"` si el nombre se sobrescribe (`this.name = 'FF'` o un campo `name`), y solo `"Error"` con mensaje vacío. Antes, con tipo estático daba `No member 'toString' on type 'Error'` y, a través de `any` (`catch (e: any)`), fallaba en ejecución con `toString is not a function`.

- Con tipo estático se emite la llamada `Error::toString` (builtin que lanza `TypeError` si el receptor no es un objeto de error); a través de `any` la ruta dinámica reconoce el receptor de error antes de lanzar `... is not a function`.
- Un `toString()` propio de la subclase se respeta cuando el tipo estático es la subclase o `any`. Con una referencia tipada como la base (`const e: Error = new F()`) se usa el de `Error`: es el límite ya documentado de que una llamada por referencia de base se resuelve estáticamente.
- Los receptores que no son errores no cambian: `5`, `'s'`, `[1]`, `true` a través de `any` siguen dando `toString is not a function`, y un `toString()` de usuario sigue funcionando.

## `instanceof` contra una clase genérica

`x instanceof G` (con `class G<T>`) comprueba la clase y no los argumentos de tipo (se borran en ejecución). Estrecha:

- una unión `A | G<number>` a `G<number>` en la rama verdadera y la elimina de la falsa (también con `else`, salida anticipada, `&&`, ternario, caminos de propiedad como `this.p`, bucles);
- `any` / `unknown` a `G<any>` (igual que TypeScript);
- `G<number> | G<string>` conserva ambos miembros (no hay estrechamiento incorrecto bajo borrado), `G` y `H` no se cruzan, y un objetivo no genérico ya conserva los miembros de subclases genéricas.

Antes el estrechamiento no actuaba con objetivos genéricos (`No member 'v' on type 'A | G<number>'`).

## Clases homónimas con bases distintas

`a.ts: export class E extends Error {}` y `b.ts: export class E {}` (sin miembros) compilaban y fallaban en la primera invocación con `BytecodeVerificationException` del enlazador. Ahora `BuildAsync` lo rechaza con el mismo tipo de excepción, el nombre de la clase y los dos archivos. Las clases vacías homónimas con la misma base siguen aceptándose.

Orden de comprobaciones en `DuplicateClassValidator`: primero la existente («same-named classes with members in different modules», `InvalidOperationException`), y solo después la de linaje; así los programas que ya fallaban con el mensaje antiguo (p. ej. `E extends TypeError` frente a `E extends RangeError` con miembros) conservan mensaje y tipo.

## Límites que siguen abiertos (RT-74)

- `Error.captureStackTrace(e)`: `Undefined symbol: 'Error'` (falta un objeto estático `Error`; un no-op bastaría para compatibilidad de fuentes).
- `AggregateError`: el tipo existe pero sin los miembros `message` ni `errors`.
- `new.target`: error de parser genérico (`Expected identifier, got Dot`) en lugar de un diagnóstico dedicado.
- `e.stack` es `"Name: message"` sin marcos, como estaba documentado.

Pruebas: `ErrorToStringTests.cs`, `GenericInstanceofNarrowingTests.cs`, `DuplicateClassDiagnosticTests.cs`.
