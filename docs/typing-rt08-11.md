# Tipado: `await`, métodos abreviados e interfaces

## `await` y `Awaited<T>`

- `await x` tiene el tipo `Awaited<typeof x>`: `Promise<U>` da `Awaited<U>`, una unión se resuelve miembro a miembro
  (`Response | Promise<Response>` da `Response`, `string | Promise<number>` da `string | number`) y `T | null` conserva `null`.
- `any`, `unknown`, parámetros de tipo y tipos sin `Promise` no cambian; solo se avisa "Awaiting non-promise type"
  cuando ningún miembro es `Promise`.
- Una función o lambda `async` con tipo de retorno contextual `C` devuelve `Promise<Awaited<C>>`; el cuerpo
  se comprueba contra `Awaited<C>`. Por eso `reg(async (n) => new R())` se acepta donde se espera `(n) => R | Promise<R>`.
- Al sustituir parámetros de tipo, `Promise<T>` con `T = R | Promise<R>` se aplana.
- Límite: los objetos con `then` (thenables) no se desenvuelven.

## Métodos abreviados, `extends` e interfaces

- `{ name(params): T { body } }` es azúcar de `{ name: function(params): T { body } }`: `this` propio, sin enlace del
  nombre dentro del cuerpo. Admite `async`, nombre calculado `[k]() {}`, nombres de cadena/número y genéricos.
  `get`, `set` y `async` siguen siendo nombres normales (`{ get: 1 }`, `{ get() {} }`, `{ async: 3 }`).
- Con una interfaz como tipo esperado, los parámetros sin anotar toman el tipo del miembro de la interfaz.
- `get x() {}` / `set x(v) {}` y `*gen() {}` / `async *gen() {}` en literales dan un solo error ("... not supported").
- Límite: `this` dentro de un método abreviado (o una flecha dentro de él) es un error de compilación, porque el receptor no
  se pasa en llamadas `o.m()`. Una `function` explícita guardada en una propiedad no tiene esta restricción.
- `interface B extends A, C<T>`: se registran las bases (`ExtendedInterfaces`); búsqueda de miembros, asignabilidad de
  literales y de clases sobre `B` incluyen los miembros heredados (el propio gana). Ciclo (`A extends B`, `B extends A`, o
  `A extends A`) y base que no es interfaz son un solo error. Los argumentos de tipo de una base genérica se sustituyen
  según [`typing-rt36-38.md`](typing-rt36-38.md).
- `open?(c): R` en una interfaz es una propiedad opcional de tipo función: puede faltar en el literal; se llama tras
  comprobar `!== null`.
- Límites: un literal guardado en una variable tiene tipo `Object` y no se asigna estructuralmente a una interfaz; las
  sobrecargas de método en una interfaz se pisan (gana la última); `class X implements I` no se comprueba al declarar,
  solo al asignar a `I`; `new o.m()` no se parsea.
