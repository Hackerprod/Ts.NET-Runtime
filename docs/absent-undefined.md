# RT-25: una propiedad ausente se lee `undefined`, no `null`

Una clave propia que nunca se escribió (o se borró con `delete`) se lee `undefined` (`TsValue.Void`). Un `null` explícito sigue siendo `null` (`TsValue.Null`).

## Semántica

| Expresión | Antes | Ahora |
|---|---|---|
| `o.ausente === undefined` (`any`, literal, resultado de `JSON.parse`, `x?:`) | false | true |
| `o.ausente === null` | true | false |
| `o.ausente == null` / `== undefined` | true | true |
| `typeof o.ausente` (tipo `any`) | `"object"` | `"undefined"` |
| `"" + o.ausente`, plantillas | `"null"` | `"undefined"` |
| campo de clase declarado sin inicializador | `null` | `undefined` |
| campo `y: T \| null = null` | `null` | `null` |
| clave escrita con `null` (`{n: null}`, `JSON.parse('{"a":null}')`) | `null` | `null` |
| clave escrita con `undefined` | presente, `in` true | igual |
| `delete o.a; o.a` | `null` | `undefined` |
| `"k" in o`, `Object.keys`, spread, `JSON.stringify` | por presencia de clave | igual |
| `"foo" in arr` | true (error) | false; `length` y los índices propios sin hueco dan true |
| `arr[5] === null`, `arr.foo`, `set.foo`, miembro desconocido de regex | true / `null` | false / `undefined` |
| `switch` sobre clave ausente | coincide con `case null` | coincide con `case undefined` |
| `0 === undefined`, `0 === null`, `0 == null` (operando numérico) | true | false |
| `JSON.parse('{"a":null}').b === undefined` | false | true |

Cambio de IR: `===`, `!==`, `==` y `!=` con un literal `null` o `undefined` usan siempre la igualdad genérica, nunca la comparación numérica tipada. Así `g[k] === undefined` sobre un `Record<string, number[]>` y `n === null` sobre un `number | null` que vale 0 se comportan como en JS.

No cambian: `'x' in null` sigue siendo permisivo (en JS lanza `TypeError`; queda como ticket aparte). `null.x` y `undefined.x` lanzan `TypeError` desde RT-55 etapa 3 (ver [`null-reads.md`](null-reads.md)). Tampoco cambia el tipado estático (`typeof` de una expresión `number` o `string` se pliega en compilación; `a.x + 1` tipado sobre un campo ausente sigue dando 1 porque la aritmética tipada trata `undefined` como 0).

## Desviación: campos de clase y `useDefineForClassFields`

Un campo declarado y no inicializado no se materializa: la instancia no tiene esa clave. Se lee `undefined`, `"campo" in obj` es false y `Object.keys` no lo lista. Es el modelo de TypeScript por debajo de ES2022 (`useDefineForClassFields=false`). Con ES2022 o semántica `define`, JS crearía la clave con valor `undefined` (`in` true, `Object.keys` la lista). Es una desviación deliberada y coherente con `JSON.stringify` y el spread, que dan el mismo resultado en ambos modelos. No hace falta distinguir objetos sueltos de instancias de clase.

## Cambios visibles para el anfitrión

1. `TsObject.GetField` devuelve `TsVoid` para una clave ausente (antes `TsNull`). El código C# que compruebe `is TsNull` debe comprobar también `TsVoid`. `Marshaller.ToManaged` convierte ambos en `null` de CLR, y `FromManaged(null)` sigue dando `TsNull`. Una propiedad CLR nula de un objeto envuelto es una clave presente con `TsNull`.
2. Los campos de clase declarados sin inicializador están ausentes (ver arriba).
3. Los guiones que comprobaban `=== null` sobre un miembro ausente deben usar `== null` o `=== undefined`. Los `== null` y los valores devueltos explícitamente como `null` no cambian.

`RuntimeValue`/`RuntimeObject.GetField` (`TypeSharp.Runtime`) queda fuera de alcance: es un modelo antiguo sin valor `undefined` y nada lo referencia.

## Pruebas

`AbsentIsUndefinedTests` (Tests) y `AbsentIsUndefinedVmTests` (VM); además se corrigieron las pruebas que fijaban `null` para claves ausentes (campos de clase sin inicializar, `in` sobre arrays, índices ausentes, `typeof` de miembros desconocidos).
