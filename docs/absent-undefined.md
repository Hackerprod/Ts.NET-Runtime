# Una propiedad ausente se lee `undefined`, no `null`

Una clave propia que nunca se escribió (o se borró con `delete`) se lee `undefined` (`TsValue.Void`). Un `null` explícito sigue siendo `null` (`TsValue.Null`).

## Semántica

| Expresión | Resultado |
|---|---|
| `o.ausente === undefined` (`any`, literal, resultado de `JSON.parse`, `x?:`) | true |
| `o.ausente === null` | false |
| `o.ausente == null` / `== undefined` | true |
| `typeof o.ausente` (tipo `any`) | `"undefined"` |
| `"" + o.ausente`, plantillas | `"undefined"` |
| campo de clase declarado sin inicializador | `undefined` |
| campo `y: T \| null = null` | `null` |
| clave escrita con `null` (`{n: null}`, `JSON.parse('{"a":null}')`) | `null` |
| clave escrita con `undefined` | presente, `in` true |
| `delete o.a; o.a` | `undefined` |
| `"k" in o`, `Object.keys`, spread, `JSON.stringify` | por presencia de clave |
| `"foo" in arr` | false; `length` y los índices propios sin hueco dan true |
| `arr[5] === null`, `arr.foo`, `set.foo`, miembro desconocido de regex | false / `undefined` |
| `switch` sobre clave ausente | coincide con `case undefined` |
| `0 === undefined`, `0 === null`, `0 == null` (operando numérico) | false |
| `JSON.parse('{"a":null}').b === undefined` | true |

`===`, `!==`, `==` y `!=` con un literal `null` o `undefined` usan siempre la igualdad genérica, nunca la comparación numérica tipada: `g[k] === undefined` sobre un `Record<string, number[]>` y `n === null` sobre un `number | null` que vale 0 se comportan como en JS.

Límites: `null.x` y `undefined.x` lanzan `TypeError` (ver [`null-reads.md`](null-reads.md)). El tipado estático no cambia: `typeof` de una expresión `number` o `string` se pliega en compilación, y `a.x + 1` tipado sobre un campo ausente da 1 porque la aritmética tipada trata `undefined` como 0.

## Campos de clase y `useDefineForClassFields`

Un campo declarado y no inicializado no se materializa: la instancia no tiene esa clave. Se lee `undefined`, `"campo" in obj` es false y `Object.keys` no lo lista. Es el modelo de TypeScript por debajo de ES2022 (`useDefineForClassFields=false`); con semántica `define`, JS crearía la clave con valor `undefined`. `JSON.stringify` y el spread dan el mismo resultado en ambos modelos.

## Frontera con el anfitrión

1. `TsObject.GetField` devuelve `TsVoid` para una clave ausente. El código C# que compruebe `is TsNull` debe comprobar también `TsVoid`. `Marshaller.ToManaged` convierte ambos en `null` de CLR, y `FromManaged(null)` da `TsNull`. Una propiedad CLR nula de un objeto envuelto es una clave presente con `TsNull`.
2. Los campos de clase declarados sin inicializador están ausentes.
3. Un guion que compruebe `=== null` sobre un miembro ausente debe usar `== null` o `=== undefined`.

`RuntimeValue`/`RuntimeObject.GetField` (`TypeSharp.Runtime`) es un modelo antiguo sin valor `undefined` que nada referencia y queda fuera.
