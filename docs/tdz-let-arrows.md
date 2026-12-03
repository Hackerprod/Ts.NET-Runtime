# Uso de un `let` con flecha antes de su inicializador

Los nombres `let f = <flecha>` están en ámbito en todo su bloque (para recursión y recursión mutua). Leer uno antes de que se ejecute su inicializador lanza un `ReferenceError` capturable con el mensaje de V8 `Cannot access 'f' before initialization` (`TypeSharpScriptException` con `ScriptClassName == "ReferenceError"` si nadie lo captura).

## Casos que lanzan

| Caso | Resultado |
|---|---|
| `const r = f(); let f = () => 1;` | `ReferenceError` |
| `arr.map(f)`, `forEach`, `filter`, `find`, `findIndex`, `findLast`, `some`, `every`, `flatMap`, `reduce`, `sort(f)`, `toSorted(f)`, `Array.from(x, f)` antes del `let` | `ReferenceError` |
| `const g = f`, `f === undefined`, `f ?? x`, `f?.()`, `f!()`, `f(...a)`, `{ f }`, `[f]`, desestructuración, `JSON.stringify({ a: f })` antes del `let` | `ReferenceError` en la lectura |
| una función declarada (o un método de clase) llama a `f` antes del `let`: `h(); let f = ...; function h() { return f(); }` | `ReferenceError` |
| nivel de módulo: `early(); let K = ...; function early() { return K(); }` | `ReferenceError` |
| cuerpo de un bucle: en la segunda vuelta, `f()` antes de `let f = () => 7` | `ReferenceError` en cada vuelta (no se llama al cierre de la vuelta anterior) |

Cubre también generadores, `async`, `try/finally` (el `finally` se ejecuta y luego se propaga el error), `continue` con etiqueta y las cajas por iteración. `a.map(null)` y los demás errores de anfitrión no relacionados no cambian.

## Diseño

- Centinela: `TsVoid` con nombre interno (`TdzName`), una instancia por nombre; un centinela que se escapase se comportaría como `undefined`.
- Binder: un `let` con flecha se marca `NeedsTdzInit` si puede alcanzarse antes de inicializarse: se lee mientras está pendiente (excepto desde el cuerpo diferido de una flecha anterior separada solo por declaraciones de función, para que la recursión mutua `let a = () => b(); let b = ...` no cambie) o se lee desde el cuerpo de una función declarada, miembro de clase o flecha `const` salvo que nada ejecutable preceda a la declaración (prefijo inerte: funciones, tipos, imports, `let` con literal o flecha, clases sin decoradores ni miembros estáticos). Las lecturas anticipadas que no son el callee de una llamada llevan además una comprobación.
- IR: los símbolos marcados guardan el centinela en cada entrada al bloque (caja nueva si está capturado, la ranura si no) y una vez por carga a nivel de módulo. Las lecturas marcadas añaden `Tdz::<check>`; el callee de una llamada no necesita comprobación porque la rama de fallo de la llamada lanza el `ReferenceError`.
- VM: `Tdz::<uninit>` y `Tdz::<check>` son entradas de `Builtins` con atajo al principio de `Opcodes.Call`; `NotAFunctionError` e `InvokeCallableCore` lanzan `ReferenceError` si el callee es el centinela.
- Imagen: versión 22 (`TdzVersion`), escrita solo si hay una llamada `Tdz::`. Las imágenes anteriores se cargan; una VM anterior rechaza una v22 al cargar. El verificador exige aridad fija (1 y 2). Un nombre inexistente sigue siendo `Undefined symbol`. La v23 de `for...of` perezoso envuelve a esta con las mismas reglas: ver [`lazy-for-of.md`](lazy-for-of.md).

## Coste

- Un programa sin referencia anticipada posible emite bytecode idéntico y no paga nada.
- Un programa marcado pero correcto (una devolución de llamada registrada antes de la declaración y llamada después, una función declarada que lee un `let` con flecha posterior tras una sentencia no inerte, `export { K }` antes de `let K`, un método de clase de módulo que lee un `let` posterior) crece unas decenas de bytes (una inicialización por entrada al bloque y una comprobación por lectura) y no cambia de resultado.
- La inicialización por entrada al bloque tiene un coste pequeño en bucles muy cortos; el callee de una llamada no paga comprobación.

## Límites

- `new f()`, `f ??= ...` y `f = ...` antes de inicializar no lanzan (la asignación y la creación no pasan por la rama de fallo de llamada). `typeof f` se pliega a `"function"`.
- Las flechas `const` y las clases usadas antes de su declaración son permisivas (en JS lanzarían): son estáticas o se elevan por el compilador, y `function make() { return new Later(); } class Later {}` es código legal habitual. Un `let`/`const` con valor no función leído antes de su declaración es error de compilación (`Undefined symbol`).
- Sombreado: `const x = 1; { r = x; const x = 2; }` lee el `x` exterior; no se detecta. Los `case` de un `switch` no se elevan (referencia entre cláusulas es error de compilación).
- El prefijo inerte supone que los decoradores no tienen efecto en ejecución; si lo tuvieran, `IsInertStatement` debe revisarse.
- El error se lanza en la lectura o en la llamada, no en una lectura anterior de otra posición de la misma expresión.
