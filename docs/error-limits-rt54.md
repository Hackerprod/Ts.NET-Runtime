# Límites de `Error`: toString, instanceof genérico, clases homónimas

Sin cambio de bytecode ni de versión de imagen.

## `e.toString()`

`Error` y todas sus subclases (`TypeError`, `RangeError`, clases de usuario) tienen `toString()`: `"Error: x"`, `"TypeError: x"`, `"FF: q"` si el nombre se sobrescribe (`this.name = 'FF'` o un campo `name`), y solo `"Error"` con mensaje vacío. Funciona con tipo estático y a través de `any` (`catch (e: any)`).

- Con tipo estático se emite la llamada `Error::toString` (builtin que lanza `TypeError` si el receptor no es un objeto de error); a través de `any` la ruta dinámica reconoce el receptor de error antes de lanzar `... is not a function`.
- Un `toString()` propio de la subclase se respeta cuando el tipo estático es la subclase o `any`. Con una referencia tipada como la base (`const e: Error = new F()`) se usa el de `Error`: una llamada por referencia de base se resuelve estáticamente.
- Los receptores que no son errores no cambian: `5`, `'s'`, `[1]`, `true` a través de `any` dan `toString is not a function`, y un `toString()` de usuario sigue funcionando.

## `instanceof` contra una clase genérica

`x instanceof G` (con `class G<T>`) comprueba la clase y no los argumentos de tipo (se borran en ejecución). Estrecha:

- una unión `A | G<number>` a `G<number>` en la rama verdadera y la elimina de la falsa (también con `else`, salida anticipada, `&&`, ternario, caminos de propiedad como `this.p`, bucles);
- `any` / `unknown` a `G<any>` (igual que TypeScript);
- `G<number> | G<string>` conserva ambos miembros, `G` y `H` no se cruzan, y un objetivo no genérico conserva los miembros de subclases genéricas.

## Clases homónimas con bases distintas

`a.ts: export class E extends Error {}` y `b.ts: export class E {}` (sin miembros) se rechazan en `BuildAsync` con `BytecodeVerificationException`, el nombre de la clase y los dos archivos. Las clases vacías homónimas con la misma base se aceptan.

Orden de comprobaciones en `DuplicateClassValidator`: primero la de miembros (`same-named classes with members in different modules`, `InvalidOperationException`) y solo después la de linaje; así `E extends TypeError` frente a `E extends RangeError` con miembros conserva el mensaje y el tipo de la primera.

## Límites

- `Error.captureStackTrace(e)`: `Undefined symbol: 'Error'` (no hay objeto estático `Error`).
- `AggregateError`: el tipo existe pero sin los miembros `message` ni `errors`.
- `new.target`: error de parser genérico (`Expected identifier, got Dot`), sin diagnóstico dedicado.
- `e.stack` es `"Name: message"` sin marcos.
