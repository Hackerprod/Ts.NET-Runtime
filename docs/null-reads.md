# Lecturas de miembros sobre `null` y `undefined`

## Opción: `ThrowOnNullishMemberRead` (activada por defecto)

Leer un miembro o un elemento de `null`/`undefined` lanza un `TypeError` de script, como JavaScript.

```csharp
// Comportamiento de JavaScript (por defecto)
var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir).BuildAsync();

// Lecturas permisivas (undefined.y devuelve null)
var lenient = await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir)
    .ThrowOnNullishMemberRead(false)
    .BuildAsync();
```

- A nivel de VM: `new Interpreter(limits, new VMRuntimeOptions { ThrowOnNullishMemberRead = false })`.
- CLI: `typesharp --lenient-reads <file.ts> [function]` y `typesharp --lenient-reads --watch <directory>`.
- El valor se copia al construir (`BuildAsync()` / `new Interpreter(...)`): cambiarlo después no altera un runtime ya construido, y dos runtimes del mismo proceso pueden usar valores distintos. No hay estado estático ni variable de entorno.

## Comportamiento (opción activada)

| Código | Resultado |
|---|---|
| `undefined.x`, `null.x`, `o.a.b` con `a` ausente o nulo, `o["k"]`, `o[3]` sobre `undefined`/`null` | `TypeError: Cannot read properties of undefined (reading 'x')` (o `of null`) |
| `o.x += 1`, `o.x++`, `o.x ??= v` sobre un receptor nulo | El `TypeError` de **lectura** (la mitad de lectura se ejecuta primero, como en V8) |
| `const { a } = nullish`, `const [a] = nullish`, `{ a = 5 } = nullish`, parámetros desestructurados `({ a }) => ...` con `null`/`undefined`, `{ [k]: v } = nullish` | `TypeError` (texto de lectura, ver diferencias con V8) |
| `this.x` dentro de un método separado de su objeto (`const g = c.m; g()`) | `TypeError: Cannot read properties of undefined (reading 'x')` |
| `JSON.parse('{"name":null}').name.length`, resultados `null` de funciones del anfitrión seguidos de `.x`, campos CLR nulos de objetos del anfitrión | `TypeError` |
| `typeof n.x` con `n` nulo | `TypeError` (JS también lanza) |

El error es un `TypeError` normal: `try/catch` lo atrapa, `e instanceof TypeError` es verdadero. Si nadie lo atrapa, el anfitrión recibe `TypeSharpScriptException` con `ScriptClassName == "TypeError"`.

Solo lanza un receptor **nulo**: leer un miembro ausente de un objeto válido (`o.falta`), un índice fuera de rango (`a[5]`, `a[-1]`, `u8[10]`) o una clave ausente de un `Record` da `undefined`. El error aparece cuando ese resultado se desreferencia (`a[5].x`), igual que en JS.

Siguen en silencio: `n?.a`, `n?.[0]`, `n?.a?.b ?? 5`, `n ?? x`, `o.a && o.a.b`, `o.a !== undefined && o.a.b`, `x == null`, `"x" in o`, `const { a } = f ?? {}`, parámetros por defecto (`function f({ a = 5 } = {})` con `f()` da 5), `{...null}` y `{...undefined}` en literales de objeto. El valor por defecto de una desestructuración solo sustituye a `undefined`, no a `null`.

### Receptores tipados (llamadas y getters)

Las llamadas de instancia compiladas como llamada directa y los getters tipados no pasan por una lectura de campo, así que el compilador emite una guardia `CheckReceiver` antes de la llamada, bajo la misma opción:

- `c!.m()`, `(o.c as C).m()`, `cs[2].m()`, `rec["x"].m()`, `f().m()`, `c!.p` (getter), con `c` nulo: `TypeError: Cannot read properties of null (reading 'm')`. El método no se ejecuta con `this` nulo.
- Métodos de tipos nativos tipados sobre un receptor nulo (`a!.map(f)`, `a!.push(x)`, `s!.toUpperCase()`, `m!.get(k)`, `set!.has(k)`, `d!.getTime()`) lanzan el mismo `TypeError`.
- La guardia se evalúa antes de los argumentos (`c!.m(efecto())` no ejecuta `efecto()` si `c` es nulo), como JS.
- Se protegen todos los receptores salvo `this`, `super`, `new`, literales (de arreglo y de objeto) y lambdas; incluye variables locales y parámetros, porque los `as`, el JSON y los datos del anfitrión pueden meter `null` en código tipado (`const n: string = k.name; n.toUpperCase()` con `k.name` nulo lanza `TypeError`). Las llamadas opcionales (`c?.m()`, `c?.p ?? 4`) siguen en silencio.
- `this.m()` dentro de un método separado de su objeto no tiene guardia; el método se ejecuta y lanza en la primera lectura de `this`.
- Las guardias las emite la canalización de compilación (`TypeScriptCompilation`, carga de módulos, recarga en caliente) según la opción; el generador de IR de bajo nivel (`IRGenerator`) solo las emite con `EmitNullishReceiverGuards`.
- Las imágenes de bytecode anteriores a la versión 21 no contienen guardias: obtienen las comprobaciones de lectura pero no las de receptor tipado hasta recompilarlas (la recarga en caliente recompila).
- Una guardia es una instrucción más por llamada de instancia con receptor protegido; las lecturas `x.y` / `x[k]` no añaden coste apreciable.

## Opción desactivada

`ThrowOnNullishMemberRead(false)` devuelve las lecturas permisivas: `undefined.x`, `null.x`, `o.a.b` dan `null`; la desestructuración de `null`/`undefined` da `null`/valores por defecto; `c!.m()` ejecuta el método con `this` nulo y `a!.map(f)` lanza `InvalidOperationException` del anfitrión. No se emiten guardias: el bytecode y su versión son los de un compilador sin esta opción, y una imagen compilada con la opción activada y ejecutada con ella desactivada trata cada guardia como un no-op.

Lanzan en ambos modos: `null[k]`, los almacenes sobre `null`/`undefined` ([`null-stores.md`](null-stores.md)), `o.m()` y `delete` ([`null-calls.md`](null-calls.md)), el spread, `for...of` y el resto de arreglo sobre una fuente nula ([`iteration-nullish.md`](iteration-nullish.md)) y las desestructuraciones con resto sobre una fuente nula (`const { ...r } = null`, `const [a, ...r] = null`: `Cannot destructure 'null' as it is null.`, `undefined is not iterable (cannot read property Symbol(Symbol.iterator))`, `null is not iterable`).

## Diferencias con V8

| Caso | Aquí | V8 |
|---|---|---|
| `undefined.x`, `null.x`, `o[k]`, compuestos | idéntico | `Cannot read properties of undefined (reading 'x')` |
| `const { a } = null`, `({ a }) => a` con `null` | `Cannot read properties of null (reading 'a')` | `Cannot destructure property 'a' of 'null' as it is null.` |
| `const [a] = null` | `Cannot read properties of null (reading '0')` | `null is not iterable` |
| `const { ...r } = null` | `Cannot destructure 'null' as it is null.` | igual |
| `undefined[{}]` | `reading '[object Object]'` | igual |
| `(n?.a).b` | `Cannot read properties of a nullish optional chain result` | `Cannot read properties of undefined (reading 'b')` |

## Límites

- `"x" in undefined` y `"x" in null` lanzan `TypeError` (ver [`iteration-nullish.md`](iteration-nullish.md)).
- `o.m(args)` sobre un receptor no tipado (despacho dinámico) evalúa los argumentos antes de lanzar el `TypeError`; en JS se lanza antes. Con receptores tipados con guardia el orden es el de JS.
- El resto de un arreglo sobre fuentes que no son arreglos (`const [x, ...r] = "abc"`, un `Set`, un `Map`, un generador) lanza `InvalidOperationException` del anfitrión ("Array rest binding requires an array value") en ambos modos.
- La aritmética tipada trata `undefined` como 0 (`a.x + 1` con `x` ausente da 1, ver [`absent-undefined.md`](absent-undefined.md)); no es una lectura de un receptor nulo.

## Notas para anfitriones

- `Marshaller`: un campo ausente es una lectura sobre un objeto válido (no lanza); lanza solo un receptor nulo. `svc.getUser().name` lanza si el servicio devuelve `null`; `dto.child.name` lanza si `child` es nulo en CLR; `dto.name?.length` sigue en silencio.
- Reversión: `.ThrowOnNullishMemberRead(false)` en el constructor del runtime.
