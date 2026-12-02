# RT-55 etapa 3: lecturas de miembros sobre `null` y `undefined`

Cambios visibles para el código anfitrión y para los programas TypeScript. Pruebas: `NullishReadTests`, `NullishReadOptionTests`, `VMTests.NullDotRead_*`.

## Opción: `ThrowOnNullishMemberRead` (activada por defecto)

Leer un miembro o un elemento de `null`/`undefined` lanza un `TypeError` de script, como JavaScript. La opción está **activada** por defecto.

```csharp
// Comportamiento de JavaScript (por defecto)
var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir).BuildAsync();

// Lecturas permisivas de versiones anteriores (undefined.y devuelve null)
var lenient = await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir)
    .ThrowOnNullishMemberRead(false)
    .BuildAsync();
```

- A nivel de VM: `new Interpreter(limits, new VMRuntimeOptions { ThrowOnNullishMemberRead = false })`.
- CLI: `typesharp --lenient-reads <file.ts> [function]` y `typesharp --lenient-reads --watch <directory>`.
- El valor se copia al construir (`BuildAsync()` / `new Interpreter(...)`): cambiar el constructor o el objeto de opciones después no altera un runtime ya construido, y dos runtimes del mismo proceso pueden usar valores distintos. No hay estado estático ni variable de entorno.

## Comportamiento (opción activada)

| Código | Resultado |
|---|---|
| `undefined.x`, `null.x`, `o.a.b` con `a` ausente o nulo, `o["k"]`, `o[3]` sobre `undefined`/`null` | `TypeError: Cannot read properties of undefined (reading 'x')` (o `of null`) |
| `o.x += 1`, `o.x++`, `o.x ??= v` sobre un receptor nulo | El `TypeError` de **lectura** (la mitad de lectura se ejecuta primero, como en V8); antes decía `Cannot set properties` |
| `const { a } = nullish`, `const [a] = nullish`, `{ a = 5 } = nullish`, parámetros desestructurados `({ a }) => ...` con `null`/`undefined`, `{ [k]: v } = nullish` | `TypeError` (texto de lectura, ver diferencias con V8) |
| `this.x` dentro de un método separado de su objeto (`const g = c.m; g()`) | `TypeError: Cannot read properties of undefined (reading 'x')` |
| `JSON.parse('{"name":null}').name.length`, resultados `null` de funciones del anfitrión seguidos de `.x`, campos CLR nulos de objetos del anfitrión | `TypeError` |
| `typeof n.x` con `n` nulo | `TypeError` (JS también lanza) |

El error es un `TypeError` normal: `try/catch` lo atrapa, `e instanceof TypeError` es verdadero. Si nadie lo atrapa, el anfitrión recibe `TypeSharpScriptException` con `ScriptClassName == "TypeError"`.

Solo lanza un receptor **nulo**: leer un miembro ausente de un objeto válido (`o.falta`), un índice fuera de rango (`a[5]`, `a[-1]`, `u8[10]`) o una clave ausente de un `Record` sigue dando `undefined`. El error aparece cuando ese resultado se desreferencia (`a[5].x`), igual que en JS.

Siguen en silencio, con la opción activada: `n?.a`, `n?.[0]`, `n?.a?.b ?? 5`, `n ?? x`, `o.a && o.a.b`, `o.a !== undefined && o.a.b`, `x == null`, `"x" in o`, `const { a } = f ?? {}`, parámetros por defecto (`function f({ a = 5 } = {})` con `f()` da 5), `{...null}` y `{...undefined}` en literales de objeto. La regla RT-39 no cambia: el valor por defecto de una desestructuración solo sustituye a `undefined`, no a `null`.

### Receptores tipados (llamadas y getters)

Pendiente de la parte 3b de esta etapa: las llamadas de instancia compiladas como llamada directa (`c!.m()`, `a!.map(f)`, `s!.toUpperCase()`, `m!.get(k)`, `d!.getTime()`) y los getters tipados sobre un receptor nulo todavía no pasan por una lectura de campo y conservan su comportamiento anterior (el método se ejecuta con `this` nulo o lanza la excepción propia del tipo nativo). `a!.length`, `m!.size` y `this.x` sí lanzan.

## Opción desactivada

`ThrowOnNullishMemberRead(false)` devuelve las lecturas permisivas de la versión anterior: `undefined.x`, `null.x`, `o.a.b` dan `null`; la desestructuración de `null`/`undefined` da `null`/valores por defecto; los receptores tipados nulos conservan su comportamiento anterior.

No está "congelado" en un caso: las desestructuraciones con resto sobre una fuente nula (`const { ...r } = null`, `const { [k]: v, ...r } = undefined`, `const [...r] = undefined`, `const [a, ...r] = null`) lanzaban una `InvalidOperationException` del anfitrión que ningún `try/catch` atrapaba. Ahora lanzan `TypeError` de script **en ambos modos** (`Cannot destructure 'null' as it is null.`, `undefined is not iterable (cannot read property Symbol(Symbol.iterator))`, `null is not iterable`).

Siguen lanzando en ambos modos, como desde las etapas 1 y 2: `null[k]`, los almacenes sobre `null`/`undefined`, `o.m()`, `delete`.

## Diferencias con V8

| Caso | Aquí | V8 |
|---|---|---|
| `undefined.x`, `null.x`, `o[k]`, compuestos | idéntico | `Cannot read properties of undefined (reading 'x')` |
| `const { a } = null`, `({ a }) => a` con `null` | `Cannot read properties of null (reading 'a')` | `Cannot destructure property 'a' of 'null' as it is null.` |
| `const [a] = null` | `Cannot read properties of null (reading '0')` | `null is not iterable` |
| `const { ...r } = null` | `Cannot destructure 'null' as it is null.` | igual |
| `undefined[{}]` | `reading '[object Object]'` | igual |
| `(n?.a).b` | `Cannot read properties of a nullish optional chain result` (sin cambios) | `Cannot read properties of undefined (reading 'b')` |

Las pruebas de desestructuración comprueban `instanceof TypeError` y el prefijo estable, no el texto exacto de V8.

## Límites conocidos (siguen fuera de esta etapa)

- `[...undefined]` y `for (x of undefined)` lanzan una `InvalidOperationException` del anfitrión (`Cannot spread null or undefined`), no un `TypeError`, en ambos modos.
- `"x" in undefined` y `"x" in null` devuelven `true` (en JS lanzan `TypeError`).
- `o.m(args)` sobre un receptor no tipado (despacho dinámico) evalúa los argumentos antes de lanzar el `TypeError`; en JS se lanza antes. Para receptores tipados con guardia, el orden es el de JS.
- Las lecturas que el compilador resuelve a constantes o a operaciones tipadas sin pasar por el intérprete (por ejemplo un campo numérico tipado que se sabe presente) no cambian.

## Notas para anfitriones

- `Marshaller`: un campo ausente es una lectura sobre un objeto válido (no lanza); lanza solo un receptor nulo. `svc.getUser().name` lanza si el servicio devuelve `null` (antes devolvía `null`); `dto.child.name` lanza si `child` es nulo en CLR; `dto.name?.length` sigue en silencio.
- Reversión: `.ThrowOnNullishMemberRead(false)` en el constructor del runtime.
- Antes de etiquetar una versión se recomienda ejecutar los scripts reales del anfitrión con la opción activada y comparar los registros con la opción desactivada.
