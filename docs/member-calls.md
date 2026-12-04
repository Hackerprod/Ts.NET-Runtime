# Llamadas a miembros por nombre

## Cómo funciona

Una llamada por nombre (`x.m()` con `x` de tipo interfaz, `any`, unión o parámetro de tipo) busca en cada ejecución la función `Clase::m` de la clase del receptor.

Cuando el receptor es una instancia cuya clase no tiene esa función, la llamada ejecuta la primera función que ese sitio de llamada resolvió antes; así funciona un método heredado cuando el sitio ya ejecutó la clase que lo declara.

Los literales de objeto, arreglos, primitivos y objetos builtin no reutilizan la función de otro receptor.

Los métodos estáticos llevan en la imagen una cadena constante sin uso, y un estático de la clase del receptor no sustituye a la función que el sitio resolvió antes.

## Límites

- Un método heredado llamado por nombre lanza `TypeError: m is not a function` si el sitio no ejecutó antes una clase que lo declare.
- Una instancia cuya clase no tiene ni hereda `m` ejecuta la función `m` que el sitio resolvió antes, aunque las clases no tengan relación.
- Con varios niveles de redefinición, una clase que hereda `m` ejecuta la primera que el sitio resolvió, que puede no ser la de su base.
- Un estático llamado desde una instancia por nombre se ejecuta cuando el sitio no resolvió antes otra función.
- Entre clases homónimas, `Clase::m` puede ser el método de la otra declaración, también para una instancia que debía heredar `m`.
- En una imagen compilada antes de la marca de estáticos, un `static m` de una subclase sustituye al método `m` heredado, también en un sitio que ya ejecutó la base.
- Los métodos no son virtuales en las llamadas tipadas: `b.m()` con `b: Base` ejecuta `Base::m`.
