# RT-51: `var` y el operador coma

Sin opcodes ni builtins nuevos ni cambio de versión de imagen. El bytecode de los programas que no usan `var` ni coma no cambia (GC 570, ejemplos y plantillas idénticos). Una función con `for (var ...)` que ya compilaba emite ahora bytecode distinto (la variable se eleva a la función en lugar de ser local del `for`) con los mismos resultados (`3,3,3`). Un único programa que compilaba cambia de significado: `let i = 5; for (var i = 0; ...)` daba un resultado erróneo en silencio y ahora es un error de compilación (como en JavaScript). Lo que antes era un error de compilación ahora funciona.

## Operador coma

`a, b, c` evalúa de izquierda a derecha, descarta los valores intermedios y produce el último. Se acepta en:

- cabeceras `for`: inicializador de expresión (`for (i = 0, j = 5; ...)`, también `for (i = 0; ...)`, que antes fallaba) y actualización (`i++, j--`); `continue` ejecuta la actualización completa y la copia por iteración de `let` con cierres sigue igual;
- sentencias de expresión (`a = 1, b = 2;`, cuerpo de `if` sin llaves);
- entre paréntesis: `(a, b)`, `(0, f)(x)`, `while ((i++, i < n))`, `switch ((0, 1))`, `f((1, 2))`. La rama de paréntesis de `ParsePrimary` sigue probando primero la flecha y solo después `ParseCommaExpression`, así que `(a, b) => ...`, parámetros con valor por defecto y flechas `async` no cambian. Las comas de argumentos, elementos de arreglo, propiedades de objeto y declaradores no son el operador.

Límites: `return a, b;` y `throw a, b;` siguen sin soporte (`Unexpected token: Comma`); `yield` como operando de una coma en la actualización de un `for` no se ha probado.

## `var`

Dentro de funciones (declaraciones, flechas, métodos, constructores, accesores, bloques estáticos; también generadores y `async`) `var` tiene ámbito de función con elevación:

- visible fuera del bloque, bucle, `switch`, `try`/`catch`/`finally` donde se declaró; redeclarable (`var a = 1; var a = 2;`); un solo enlace para todo el cuerpo, de modo que `for (var i...) fs.push(() => i)` da `3,3,3` (con `let`, `0,1,2`);
- **elevación real:** antes de ligar el cuerpo se recorren sus sentencias (sin entrar en funciones anidadas) y cada nombre `var` recibe un único símbolo en el ámbito de parámetros. Un uso anterior a la declaración, o desde una función anidada declarada antes, liga siempre la variable local (`undefined` hasta que se asigna) y nunca un símbolo exterior del mismo nombre;
- tipo estático: la anotación o el tipo del primer inicializador en orden de fuente (`int` literal pasa a `number`, como `let`); hasta entonces el símbolo es `any`, de modo que los usos anteriores al primer declarador se ligan como `any`;
- un `var` con el nombre de un parámetro reutiliza el parámetro: `function f(a) { var a; return a }` devuelve el argumento, `var a = 5` lo reasigna;
- `for (var x of xs)` y `for (var k in o)` se descomponen en el parser a `for (const $var_x of xs) { var x = $var_x; ... }`;
- una redeclaración con tipo distinto es un diagnóstico (`Subsequent variable declarations must have the same type`);
- `var` y `let`/`const`/`class`/`function` del mismo nombre en la misma función es el error `Identifier 'a' has already been declared`, incluidos los bloques intermedios (`let a = 1; { var a = 2 }`, `let i = 5; for (var i...)`); un `let a` en un bloque hermano o dentro de una función anidada es legal.

`var` es una palabra clave contextual: solo al comienzo de una sentencia o del inicializador de un `for`, y solo si le sigue un nombre (o `[`/`{` en la misma línea). En el resto de posiciones es un identificador corriente, así que `o.var`, `{ var: 1 }` y un campo de clase llamado `var` siguen funcionando. No hay `TokenKind` nuevo.

### Nivel de módulo

- `var a = 1;` y `export var a = 5;` directos en el nivel superior se comportan como `let` (global del módulo).
- `for (var i = 0; ...)` como sentencia del nivel superior conserva su comportamiento anterior (enlace local del `for`, compartido entre iteraciones; leer `i` después es un error de símbolo no definido).
- Cualquier otro `var` en una sentencia anidada del nivel superior (`if (c) { var q = 1; }`, bloque, `try`, `for (var x of ...)`) sigue siendo un error de compilación, ahora con un mensaje propio (`'var' is not supported inside a nested statement at module top level ...`). Habría que elevarlo al módulo; las pruebas `VarDeclarationsRemainUnsupported` y `NestedModuleLevelVarIsADiagnostic` lo fijan.

### Límites

- `var e = 2` dentro de `catch (e)` asigna la variable `e` de la función, no el parámetro del `catch` (`var e = 1; try { throw 5 } catch (e) { var e = 2 } return e` da 2; JavaScript, Anexo B, da 1).
- Un `var` de nivel de módulo se lee como un `let`: leerlo antes de su declaración es un error de compilación, no `undefined`.
- Desestructuración con `var` (`var [a, b] = ...`, `var { a } = ...`) se rechaza con `'var' destructuring is not supported; use 'let' or 'const'` (antes era un error de sintaxis; no se acepta con semántica de `let`).
- Un uso de una variable `var` a nivel de módulo desde una función declarada antes de ella es `Undefined symbol`, igual que con `let`.
- La comprobación de choques ignora los nombres de desestructuraciones `let`/`const` y el parámetro de `catch`; un `function` homónimo en el nivel superior de una función es error aquí aunque JavaScript lo permita.
- Un uso anterior al primer declarador se tipa como `any`; después el símbolo toma su tipo (las lecturas ya ligadas conservan `any`).

## API pública

Añadidos al final de sus enums: `SyntaxNodeType.SequenceExpression`, `BoundNodeKind.SequenceExpression`; nuevos tipos `SequenceExpressionSyntax` y `BoundSequenceExpression`; `VariableDeclarationSyntax.IsVar` (público). No cambia `TokenKind`.

Pruebas: `ForHeaderCommaTests.cs`, `VarStatementTests.cs`, `VarAndSequenceParserTests.cs` (Syntax.Tests).
