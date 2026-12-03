# Escrituras sobre `null` y `undefined`

## Comportamiento

Una escritura por punto (`o.x = v`), por índice (`o[k] = v`), compuesta (`o.x += 1`) o con `++` sobre un receptor `null` o `undefined` lanza un `TypeError` de script, como en JavaScript:

- `Cannot set properties of undefined (setting 'x')`
- `Cannot set properties of null (setting 'x')`

La lectura `null[k]` lanza `Cannot read properties of null (reading 'k')`.

El error es un `TypeError` normal del script: `try/catch` lo atrapa, `e instanceof TypeError` es verdadero, `e.name` y `e.message` llevan el texto de V8. Si nadie lo atrapa, el anfitrión recibe `TypeSharpScriptException` con `ScriptClassName == "TypeError"` (no `InvalidOperationException` simple).

Ejemplos que lanzan: `const n: Record<string, Record<string, number>> = {}; n["q"]["w"] = 1;` (fila interior ausente), `any.missing.x = 1`, `let o: any = undefined; o.x = 1`. Para escribir en una fila ausente se inicializa antes: `n["q"] ??= {}; n["q"]["w"] = 1`.

## Alcance

- `o.x += 1` y `o.x++` sobre un receptor nulo informan de la lectura (`Cannot read properties of null (reading 'x')`) porque la lectura se ejecuta primero, como en V8.
- Lecturas de miembros, `delete` y llamadas sobre `null`/`undefined`: ver [`null-reads.md`](null-reads.md) y [`null-calls.md`](null-calls.md).
- Cadenas opcionales (`n?.a`), `??` y `== null` no escriben. Las asignaciones lógicas (`??=`, `||=`, `&&=`) sí: sobre un receptor nulo (`undefinedValue.x ??= v`) lanzan igual que `=`; `n[k] ??= {}` funciona porque `n` es un objeto válido.
- Destinos de asignación por desestructuración (`[o.x] = [1]`) y un método separado de su objeto (`const f = c.set; f()` con `this.x = 1`, `this` indefinido) lanzan, como JavaScript en modo estricto. Los campos estáticos nulos (`C.s.x = 1`) lanzan. Los almacenes válidos (arreglo más allá de su longitud, `Uint8Array`, `Map`, objetos, JSON analizado) no cambian.
- Límite: los receptores no nulos y no objeto (números, cadenas, booleanos) conservan un no-op silencioso.

Este comportamiento es incondicional; la opción `ThrowOnNullishMemberRead` solo afecta a las lecturas.
