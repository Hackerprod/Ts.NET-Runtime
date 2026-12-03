# RT-58: uso de un `let` con flecha antes de su inicializador

Cambio visible para los programas TypeScript y para el anfitrión. Cambia el bytecode solo de los programas con una referencia anticipada posible (ver "Coste") y sube la versión de imagen a 22 para esas imágenes.

## Qué cambia

Los nombres `let f = <flecha>` están en ámbito en todo su bloque (para recursión y recursión mutua). Leer uno antes de que se ejecute su inicializador es ahora un `ReferenceError` capturable, con el mensaje de V8 `Cannot access 'f' before initialization` (`TypeSharpScriptException` con `ScriptClassName == "ReferenceError"` si nadie lo captura). Antes:

| Caso | Antes | Ahora |
|---|---|---|
| `const r = f(); let f = () => 1;` | `TypeError` «undefined is not a function» | `ReferenceError` |
| `arr.map(f)`, `forEach`, `filter`, `find`, `findIndex`, `findLast`, `some`, `every`, `flatMap`, `reduce` antes del `let` | `InvalidOperationException` del anfitrión («Value 'null' is not callable»; `reduce`: `TypeError`) | `ReferenceError` |
| `arr.sort(f)`, `toSorted(f)`, `Array.from(x, f)` antes del `let` | en silencio, sin comparador o mapeador | `ReferenceError` |
| `const g = f`, `f === undefined`, `f ?? x`, `f?.()`, `f!()`, `f(...a)`, `{ f }`, `[f]`, desestructuración, `JSON.stringify({ a: f })` antes del `let` | en silencio | `ReferenceError` en la lectura |
| una función declarada (o un método de clase) llama a `f` antes del `let`: `h(); let f = ...; function h() { return f(); }` | `TypeError` | `ReferenceError` |
| nivel de módulo: `early(); let K = ...; function early() { return K(); }` | `TypeError` «null is not a function» | `ReferenceError` |
| cuerpo de un bucle: en la segunda vuelta, `f()` antes de `let f = () => 7` | **respuesta incorrecta**: llamaba al cierre de la vuelta anterior (devolvía 7) | `ReferenceError` en cada vuelta |

El mismo arreglo cubre generadores, `async`, `try/finally` (el `finally` se ejecuta y luego se propaga el error), `continue` con etiqueta y las cajas por iteración (RT-48..RT-50). `a.map(null)` y los demás errores de anfitrión fijados por pruebas anteriores no cambian.

## Diseño

- Centinela: `TsVoid` con nombre interno (`TdzName`), una instancia por nombre. Es un `TsVoid`, así que un centinela que se escapase se comportaría como `undefined`.
- Binder: un `let` con flecha se marca `NeedsTdzInit` si puede alcanzarse antes de inicializarse: se lee mientras está pendiente (excepto desde el cuerpo diferido de una flecha anterior separada solo por declaraciones de función, para que la recursión mutua `let a = () => b(); let b = ...` no cambie) o se lee desde el cuerpo de una función declarada, miembro de clase o flecha `const` salvo que nada ejecutable preceda a la declaración (prefijo inerte: funciones, tipos, imports, `let` con literal o flecha, clases sin decoradores ni miembros estáticos). Las lecturas anticipadas que no son el callee de una llamada llevan además una comprobación.
- IR: los símbolos marcados guardan el centinela en cada entrada al bloque (caja nueva si está capturado, la ranura si no; esto arregla el bucle) y una vez por carga a nivel de módulo. Las lecturas marcadas añaden `Tdz::<check>`; el callee de una llamada no necesita comprobación porque la rama de fallo de la llamada lanza el `ReferenceError`.
- VM: `Tdz::<uninit>` y `Tdz::<check>` son entradas de `Builtins` con atajo al principio de `Opcodes.Call`; `NotAFunctionError` e `InvokeCallableCore` lanzan `ReferenceError` si el callee es el centinela.
- Imagen: versión 22 (`TdzVersion`), sobre más externo, escrita solo si hay una llamada `Tdz::` (como la v21 de RT-55). Las imágenes v21 y anteriores se cargan; una VM anterior rechaza una v22 al cargar. El verificador exige aridad fija (1 y 2). Sin cambio de diagnósticos: un nombre inexistente sigue siendo `Undefined symbol`. La v23 de RT-52 (`IterOp`) es un sobre aún más externo con las mismas reglas: ver [`lazy-for-of.md`](lazy-for-of.md).

## Coste

- Programas sin referencia anticipada posible: bytecode idéntico y velocidad igual dentro del ruido (mediana de 5 rondas en un bucle mínimo limitado por llamadas: +0,5..1,1% con la guardia de longitud y primer carácter delante de las comparaciones del atajo de `Call`; sin la guardia llegaba a +2..4%) (`GC/570`, 24 de 24 módulos, e imágenes de `samples` con el mismo hash).
- Programas marcados pero correctos (se comportan igual que antes): una devolución de llamada registrada antes de la declaración y llamada después, una función declarada que lee un `let` con flecha posterior tras una sentencia no inerte, `export { K }` antes de `let K`, un método de clase de módulo que lee un `let` posterior. Crecen entre +35 y +67 bytes (una inicialización por entrada al bloque, +27 por lectura comprobada) y no cambian de resultado.
- Tiempo, bucles de 30 000 iteraciones con cuerpo mínimo: la inicialización por entrada al bloque cuesta entre +5% y +10% con el atajo de `Call` (+9..+14% sin él; el ruido entre rondas es de unos 3%); la comprobación por lectura en una función declarada caliente que pasa un `let` posterior como valor, +4% (era +8..+14%). Las llamadas al callee y los programas sin marca no pagan nada.

## Límites (siguen en silencio, igual que antes)

- `new f()`, `f ??= ...` y `f = ...` antes de inicializar no lanzan (la asignación y la creación no pasan por la rama de fallo de llamada). `typeof f` sigue plegándose a `"function"`.
- Las flechas `const` y las clases usadas antes de su declaración siguen siendo permisivas (en JS lanzarían): son estáticas o se elevan por el compilador, y `function make() { return new Later(); } class Later {}` es código legal habitual. Un `let`/`const` con valor no función leído antes de su declaración sigue siendo error de compilación (`Undefined symbol`).
- Sombreado: `const x = 1; { r = x; const x = 2; }` lee el `x` exterior; no se detecta. Los `case` de un `switch` no se elevan (referencia entre cláusulas es error de compilación).
- El prefijo inerte supone que los decoradores no tienen efecto en ejecución en este compilador; si lo tuvieran, `IsInertStatement` debe revisarse.
- El error se lanza en la lectura o en la llamada, no en una lectura anterior de otra posición de la misma expresión.

Pruebas: `TdzTests.cs`, `TdzImageTests.cs`, `ReassignedFunctionVariableTests.cs` (`CallingALetArrowBeforeItsInitialiserFailsWithoutHanging`).
