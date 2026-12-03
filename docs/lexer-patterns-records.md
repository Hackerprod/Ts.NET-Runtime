# Regex en el lexer, `undefined` por defecto, patrones con valor por defecto y `Record` unificado

## Literales de regex

El lexer decide entre regex y división según el token significativo anterior y lee la regex como texto crudo hasta el `/` de cierre (en la misma línea). Admite `/"[^"]*"/`, `/'/`, `` /`/ ``, `/\//` y `/=+$/`.

- Regex tras: inicio de archivo, `( , = : [ ! & | ? { } ; =>`, operadores binarios y de asignación, `return void delete in instanceof throw case do else yield await default new typeof` y el `)` que cierra la cabecera de `if`/`while`/`for`.
- División tras: identificador, literal, `]`, `)` normal, `this`, `super`, `++`, `--`, `x!` (aserción no nula), y cualquier miembro tras `.` o `?.` (`o.return / 2`).
- Palabras contextuales: `of` solo introduce una regex dentro de la cabecera `for (`; en cualquier otro sitio `of / 2` es división. `yield` y `await` son siempre operadores.
- `if (x) !/z/.test(s)` es regex (el `)` es de control); `f(x)! / 2` es división.
- Una `/` sin cierre en la línea es división; el parser conserva su reconstrucción por tokens como último recurso (también para `/=`) y el error `Unterminated regular expression literal` es el habitual.
- El rango de una regex va de la `/` inicial al último carácter (banderas incluidas).
- Límites: tras `}` se asume regex (un `}` que cierra un objeto seguido de `/` en la misma expresión se lee mal); un `/` sin cierre repetido muchas veces en una línea larga cuesta O(línea) cada vez.

## `??=`, `&&=`, `||=`

Se lexan como un solo token y se desazucaran a `x = x op y`: escriben siempre (también si no cambia el valor) y evaluarían dos veces el objeto y la clave del destino, así que un destino con efectos (llamadas, `++`/`--`, asignaciones: `arr[i++] ??= 1`, `g().x ??= 1`, `o[f()] ??= v`) es un error de compilación ("must not contain calls..."): saque el receptor o la clave a una variable local. Los destinos simples (identificador, miembro, índice con operandos sin efectos) son correctos y el lado derecho solo se evalúa cuando hace falta. `||` y `&&` tienen el tipo del operando que devuelven (ver [`logical-overloads.md`](logical-overloads.md)), así que `||=` y `&&=` valen sobre cualquier tipo; un lado derecho que no encaja es error de tipos. Ninguno estrecha el tipo del destino (`x ??= 3` deja `x: number | null`).

## `f(undefined)` con parámetro por defecto u opcional

`undefined`, `T | undefined` y `T?` se aceptan para un parámetro con valor por defecto o `?` (llamadas, `new`, `super`, sobrecargas); el resto del tipo debe encajar (`f(null)` y `number | null | undefined` son error, igual que `undefined` en un parámetro obligatorio o en un tipo función `(x: number) => ...`). La variable de un parámetro `x: T | undefined = d` ve `T` en el cuerpo; el valor por defecto se valida contra el tipo declarado completo, así que `x: number | undefined = undefined` compila y conserva `number | undefined`. Con sobrecargas y parámetro por defecto, `f(undefined)` devuelve el resultado de la implementación.

## Valores por defecto en patrones de objeto

- Parser: `const { a = 5, b: { c = 3 } = {} } = o` (también parámetros, cabecera de `for...of` y asignación `({ a = 1 } = o)`), con la misma forma que `{ a: x = 5 }`. Fuera de un patrón, `({ a = 5 })` da el error de parser `Invalid shorthand property initializer`. Los nombres que son palabras clave (`{ async = 1 }`) no se soportan.
- El valor por defecto se aplica solo a `undefined` (ausente o explícito), como en JavaScript; `null` pasa tal cual (`const { a = 5 } = { a: null }` da `null`). Límite: desestructurar una fuente `null` (`const { a = 5 } = null as any`) da `null`, mientras que JavaScript lanza `TypeError`. Vale para objetos, arrays, parámetros, `for...of` y asignaciones.
- El valor por defecto es perezoso y los siguientes ven los enlaces anteriores (`{ a = 1, b = a + 1 }`). Los enlaces son `any` (sin tipado de desestructuración).
- Límite: un valor por defecto de parámetro no ve una variable introducida por un patrón de un parámetro anterior.

## `Record<string, number>` es el `Record<K, V>` general

`Record<string, number>` es `TsRecordType(string, number)`, también en `Object.fromEntries` de números. Funcionan lecturas con clave dinámica o `?.`, escrituras (`r[k] = v`, compuestas, `++`, `delete`), claves calculadas y spread en literales, y escrituras anidadas: `nested["a"]["z"] = 9`, `n[a][b] += 1`, `n["a"]["b"]["c"] = 1`. Los valores se comprueban contra `number` (`Property 'a': cannot assign ''x'' to 'number'`), `new Record<K, V>()` es error ("is a type, not a constructor"), `__proto__` se rechaza y una declaración de usuario `Record` tiene prioridad.

`constructor` y `toString` son claves normales (la lectura con punto `r.toString` se tipa `any`). Una clave ausente se lee `undefined` aunque el tipo estático sea `number`, así que `r["zz"] + 1` es 1 (no NaN) y `r[k]++` sobre una clave ausente da 1. Una lectura por índice sobre `Record | null` no se rechaza (no hay comprobación de nulo, como con cualquier otro `Record`). Se aceptan `++c`, `c--`, `delete c` y `[c] = ...` sobre la variable del record, como con un objeto cualquiera.

## Límites

- Escribir a través de una fila ausente (`n["q"]["z"] = 1` con `q` ausente) lanza `TypeError` ([`null-stores.md`](null-stores.md)); inicialice la fila antes: `n[k] ??= {}`.
- Una expresión binaria de unos 20 000 términos desborda la pila del parser/binder; la anidación profunda de paréntesis y de `else if` comparte el límite.
- `r.a **= "texto"` sobre una entrada `number` compila sin error (el operador `**` no comprueba el operando de texto).
