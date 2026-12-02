# Tipado: RT-36 a RT-38

## RT-36: `>>`, `>>>`, `>=`, `>>=` al cerrar argumentos de tipo

- El lexer sigue siendo independiente del contexto: emite un solo token `>>`, `>>>`, `>=` o `>>=`. El parser lo parte en
  sitio cuando cierra argumentos de tipo (`ConsumeCloseAngle`): el primer `>` cierra y el resto queda como el token siguiente.
- Sitios: parámetros genéricos, `Promise<...>`, tipos con nombre (`extends`, `implements`, anotaciones, `new Map<...>()`)
  y argumentos de tipo en llamadas (`f<A<B>>(x)`).
- Los intentos de análisis tentativo (`a < b >> c` se prueba antes como llamada genérica) deshacen las particiones al
  retroceder (`RestoreTentativeParse` es el único sitio que retrocede la posición). En expresiones `>>`, `>>>`, `>=` y `>>=` siguen siendo operadores.
- Un cierre sobrante (`A<B<number>>> = x`) da un solo diagnóstico.
- Huecos que no se tocan (fallan igual que antes): `(x): Array<number>=> [x]` (`>=` y luego `>`), `z >>>= 1` (el lexer no
  conoce `>>>=`), el cast `<Array<Array<number>>>a`, la expresión con coma entre paréntesis `(a, b)` y un alias `type A = X<Y>` sin `;`
  seguido de `let`.
- Pruebas: `NestedGenericParseTests` (Syntax.Tests) y `NestedGenericTypeArgumentTests`.

## RT-38: argumentos de tipo en `interface C extends B<number>`

- `ExtendedInterfaces` guarda la referencia con sus argumentos (`TsGenericType`). `TsInterfaceType.Bases()` recorre las bases
  (primero en profundidad, cada definición una vez, gana la más cercana) y compone los argumentos por la cadena:
  `E extends D<string>`, `D<U> extends B<U[]>` da `B.T = string[]`.
- Búsqueda de miembros, `AllProperties`/`AllMethods`, asignabilidad de literales y de clases, `keyof`, y la comprobación de
  miembros que faltan usan los tipos ya sustituidos. Un argumento ausente toma el valor por defecto del parámetro (`B<T = number>`); si no hay, el parámetro sigue sin sustituir (borrado).
- Los parámetros de tipo del propio método (`map<T>(x: T)`) sombrean el mapa de la base. `readonly` y el resto de campos se conservan.
- Una misma base alcanzada con argumentos distintos (`extends A<string>, A<number>`, o por dos caminos) es un error:
  `Interface 'X' cannot simultaneously extend types 'A<string>' and 'A<number>'`; argumentos idénticos no lo son.
- Salen errores nuevos y correctos que antes quedaban ocultos por el borrado (`const bad: C = { v: "no" }`, `c.put(1)`).
- No hay firmas de índice ni de llamada en interfaces (el modelo no las tiene). `class K implements B<number>` sigue sin
  comprobarse al declarar, solo al asignar a la interfaz (RT-38b). Un tipo genérico usado como fuente (`F<number>` como origen de
  una asignación estructural) sigue sin sustituir sus propios argumentos.
- Pruebas: `GenericInterfaceExtendsTests`.

## RT-37 (fase 1): `Record<K, V>`

- Nuevo tipo semántico `TsRecordType(K, V)`. El `Record<string, number>` exacto fue en esta fase un tipo aparte (GC-13, de solo lectura);
  RT-42 (RT-37b) lo unificó con este: ver [`lexer-patterns-records.md`](lexer-patterns-records.md).
- Resolución: `K` string o number da `TsRecordType`; `K` parámetro de tipo (`K extends string`) o enum también; unión o alias de
  literales (`"a" | "b"`, `keyof X`) se expande a una interfaz anónima con una propiedad por clave (literal exhaustivo, `m.a` tipado,
  clave que falta o sobrante es error); otra clave es error. Cantidad de argumentos distinta de 2 es error. Una declaración de
  usuario llamada `Record` (clase, interfaz, alias) tiene prioridad.
- Literal con tipo esperado `Record<K, V>`: cada valor se enlaza contra `V` (las lambdas toman sus parámetros de `V`, también
  `async` y método abreviado), `Property 'a': cannot assign 'X' to 'V'` si no encaja; claves de identificador, cadena y numéricas;
  claves calculadas string/number; spread de otro `Record`, de `Record<string, number>` o de un literal con valores compatibles; `__proto__` se rechaza.
- Lectura `r[k]` y `r.a` tienen tipo `V` (no `V | undefined`, igual que los arrays); `r?.[k]` da `V | null`. Una clave ausente da `null` en ejecución.
  `r[k] === undefined` compila. Índice de tipo no compatible con la clave es error.
- Escritura `r[k] = v`, `r.a = v`, compuestas y `++` se comprueban contra `V`; `delete r[k]`, `Object.keys`, `for...in` funcionan (los valores son bolsas de propiedades; no cambia IR ni VM).
- Asignabilidad: `Record<K, V>` acepta otro `Record` con `V` compatible, un `Record<string, number>` cuyo `number` encaje en `V`, un literal anónimo
  guardado en una variable con campos compatibles y, si `V` es `any`, cualquier objeto. `Record<string, string>` no se asigna a `Record<string, number>`.
- Anidado: `Record<string, Record<string, number>>` funciona y, desde RT-42, también la escritura `r["a"]["x"] = 1` (el valor interno es el mismo
  `TsRecordType`). Una fila ausente sigue siendo un no-op silencioso al escribir a través de ella (RT-55).
- Pendiente (RT-37b cerrado en RT-42): firmas de índice en interfaces y el tipo literal `{ [k: string]: V }`,
  `Partial<Record<...>>`, `Object.values`/`entries` tipados (siguen sin tipo preciso).
- Pruebas: `RecordTypeTests` (incluye la tabla de rutas de extremo a extremo).

## Known limit: missing Record keys read as null (RT-25)

A key absent from a `Record` reads as `null` at runtime while its static type is `V`.
`g[k] === undefined` is therefore false for a missing key and `g[k].push(x)` after such a check fails
with "Receiver is not an array, got null". Use `!g[k]`, `== null` or `??`. Fixing this belongs to RT-25
(`TsObject.GetField` must distinguish plain object bags from declared class fields).
