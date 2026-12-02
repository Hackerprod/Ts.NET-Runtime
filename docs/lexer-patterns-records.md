# RT-41, RT-40, RT-39, RT-42: regex en el lexer, `undefined` por defecto, patrones con valor por defecto y `Record` unificado

## RT-41 / RT-19: literales de regex

El lexer decide entre regex y división según el token significativo anterior y lee la regex como texto crudo hasta el `/` de cierre
(en la misma línea). Antes el parser la rearmaba con tokens sueltos y fallaban `/"[^"]*"/`, `/'/`, `` /`/ ``, `/\//` y `/=+$/`.

- Regex tras: inicio de archivo, `( , = : [ ! & | ? { } ; =>`, operadores binarios y de asignación, `return void delete in instanceof throw case do else yield await default new typeof` y el `)` que cierra la cabecera de `if`/`while`/`for`.
- División tras: identificador, literal, `]`, `)` normal, `this`, `super`, `++`, `--`, `x!` (aserción no nula), y cualquier miembro tras `.` o `?.` (`o.return / 2`).
- Palabras contextuales: `of` solo introduce una regex dentro de la cabecera `for (`; en cualquier otro sitio `of / 2` es división. `yield` y `await` son siempre operadores.
- `if (x) !/z/.test(s)` es regex (el `)` es de control); `f(x)! / 2` es división.
- Una `/` sin cierre en la línea sigue siendo división; el parser conserva su reconstrucción por tokens como último recurso (ahora también para `/=`) y el error `Unterminated regular expression literal` no cambia.
- El rango de una regex ya no tiene ancho cero: va de la `/` inicial al último carácter (banderas incluidas).
- Residuo: tras `}` se asume regex (un `}` que cierra un objeto seguido de `/` en la misma expresión se lee mal; en la práctica no se escribe). Una regex multilínea hecha de tokens por el último recurso del parser sigue aceptándose como antes.
- Limitación previa sin cambio: un `/` sin cierre repetido muchas veces en una línea larga cuesta O(línea) cada vez.

## RT-41b: `??=`, `&&=`, `||=`

Ahora se lexan como un solo token. El binder ya los desazucaraba a `x = x op y`, por lo que: escriben siempre (también si no cambia el valor),
y evaluarían dos veces el objeto y la clave del destino, así que un destino con efectos (llamadas, `++`/`--`, asignaciones: `arr[i++] ??= 1`, `g().x ??= 1`, `o[f()] ??= v`)
es un error de compilación ("must not contain calls..."): hay que sacar el receptor o la clave a una variable local. Destinos simples (identificador, miembro, índice con operandos sin efectos) son correctos y el lado derecho solo se evalúa cuando hace falta. No estrechan el tipo (`x ??= 3` deja `x: number | null`;
RT-10 pendiente). Desde RT-53 `||` y `&&` tienen el tipo del operando que devuelven (ver [`logical-overloads.md`](logical-overloads.md)), así que `||=` y `&&=` valen sobre `boolean`, `number`, `string`, miembros e índices; un lado derecho que no encaja sigue siendo error de tipos. Tampoco estrechan el tipo del destino (RT-10).

## RT-40: `f(undefined)` con parámetro por defecto u opcional

`undefined`, `T | undefined` y `T?` se aceptan para un parámetro con valor por defecto o `?` (llamadas, `new`, `super`, sobrecargas); el resto del
tipo debe encajar (`f(null)` y `number | null | undefined` siguen siendo error, igual que `undefined` en un parámetro obligatorio o en un
tipo función `(x: number) => ...`). La variable de un parámetro declarado `x: T | undefined = d` ve `T` en el cuerpo; el valor por defecto se
valida contra el tipo declarado completo, así que `x: number | undefined = undefined` compila y conserva `number | undefined` en el cuerpo.
Abierto aparte (RT-57): con sobrecargas `f(x: number = 1)` / `f(x: string)` y `f(undefined)`, la llamada compila y devuelve `null` en ejecución (fallo previo del despacho de sobrecargas; antes ese código no compilaba, RT-40 lo hace alcanzable).

## RT-39: valores por defecto en patrones de objeto

- Parser: `const { a = 5, b: { c = 3 } = {} } = o` (también parámetros, cabecera de `for...of` y asignación `({ a = 1 } = o)`), con la misma forma que `{ a: x = 5 }`.
  Fuera de un patrón, `({ a = 5 })` da el error de parser `Invalid shorthand property initializer` (antes: `Undefined symbol`). Los nombres que son palabras clave (`{ async = 1 }`) siguen sin soportarse.
- Cambio de comportamiento: el valor por defecto se aplica solo a `undefined` (ausente o explícito), como en JavaScript; `null` pasa tal cual. Antes también sustituía `null`
  (`const { a = 5 } = { a: null }` daba 5, ahora `null`). Efecto lateral: desestructurar una fuente `null` (`const { a = 5 } = null as any`) da `null` en lugar de 5; JavaScript lanza
  `TypeError` (pendiente, mismo grupo que RT-55). Afecta a objetos, arrays, parámetros, `for...of` y asignaciones.
- El valor por defecto es perezoso y los siguientes ven los enlaces anteriores (`{ a = 1, b = a + 1 }`). Los enlaces siguen siendo `any` (sin tipado de desestructuración).
- Límite previo: un valor por defecto de parámetro no ve una variable introducida por un patrón de un parámetro anterior.

## RT-42: `Record<string, number>` es el `Record<K, V>` general

Se retira `TsStringNumberRecordType` (GC-13); `Record<string, number>` es `TsRecordType(string, number)`, también en `Object.fromEntries` de números.
Funcionan lecturas con clave dinámica o `?.`, escrituras (`r[k] = v`, compuestas, `++`, `delete`), claves calculadas y spread en literales, y escrituras anidadas:
`nested["a"]["z"] = 9`, `n[a][b] += 1`, `n["a"]["b"]["c"] = 1`. Se conserva: valores comprobados contra `number` (`Property 'a': cannot assign ''x'' to 'number'`),
`new Record<K, V>()` es error ("is a type, not a constructor", ahora para cualquier `Record`), `__proto__` rechazado, y una declaración de usuario `Record` tiene prioridad.

Cambios visibles: `constructor` y `toString` son claves normales (la lectura con punto `r.toString` sigue tipada `any`); mensaje `Record entry 'a'` pasa a `Property 'a'`;
una clave ausente se lee `undefined` aunque el tipo estático sea `number`, así que `r["zz"] + 1` es 1 (no NaN) y `r[k]++` sobre una clave ausente da 1; una lectura por índice
sobre `Record | null` ya no se rechaza (no hay comprobación de nulo, como con cualquier otro `Record`). Se aceptan además `++c`, `c--`, `delete c` y `[c] = ...` sobre la variable
del record, igual que con un objeto cualquiera.

## Pendientes abiertos

- RT-55: un almacén sobre un receptor `undefined` (`n["q"]["z"] = 1` con la fila `q` ausente) es un no-op silencioso (JavaScript lanza `TypeError`; igual con `any`). Inicializar la fila antes:
  `n[k] ??= {}` o `if (n[k] === undefined) n[k] = {}`. Los tests lo fijan para que un cambio futuro sea deliberado.
- RT-56: una expresión binaria de unos 20 000 términos desborda la pila del parser/binder (antes y después de estos cambios).
- RT-57: despacho de sobrecargas con parámetro por defecto (ver RT-40) y `r.a **= "texto"` sobre una entrada `number`, que compila sin error (el operador `**` no comprueba el operando de texto).
