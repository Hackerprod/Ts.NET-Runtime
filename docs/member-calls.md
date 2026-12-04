# Llamadas a miembros por nombre

## Cómo funciona

Una llamada por nombre (`x.m()` con `x` de tipo interfaz, `any`, unión o parámetro de tipo) busca en cada ejecución la función `Clase::m` de la clase del receptor.

Cuando el receptor es una instancia cuya clase no tiene esa función, la llamada ejecuta la primera función que ese sitio de llamada resolvió antes; así funciona un método heredado cuando el sitio ya ejecutó la clase que lo declara.

Los literales de objeto, arreglos, primitivos y objetos builtin no reutilizan la función de otro receptor.

Los métodos estáticos llevan en la imagen una cadena constante sin uso, y un estático de la clase del receptor no sustituye a la función que el sitio resolvió antes.

Cuando varias declaraciones de la compilación comparten un nombre de clase y alguna tiene `extends`, incluidas las expresiones de clase anónimas, que se numeran por módulo, los métodos de ese nombre llevan otra cadena constante, y un sitio que ya resolvió una función la conserva para sus instancias.

Los métodos de instancia llevan otra cadena constante, y cada módulo con clases lleva además una función que nadie llama cuyas constantes enumeran sus clases y dicen de cada una si no extiende nada, si su base es la de su fila de linaje, si su base no se puede nombrar o si su nombre se declara más de una vez.

Toda clase derivada de nombre único, salvo las expresiones de clase anónimas, tiene fila de linaje, así que la imagen de su módulo es de versión 20.

Una recarga que cambia esas listas, el linaje o las cadenas de nombre compartido en un módulo cuya fuente no cambió sustituye también ese módulo.

## Límites

- Un método heredado llamado por nombre lanza `TypeError: m is not a function` si el sitio no ejecutó antes una clase que lo declare.
- Una instancia cuya clase no tiene ni hereda `m` ejecuta la función `m` que el sitio resolvió antes, aunque las clases no tengan relación.
- Con varios niveles de redefinición, una clase que hereda `m` ejecuta la primera que el sitio resolvió, que puede no ser la de su base.
- Un estático llamado desde una instancia por nombre se ejecuta cuando el sitio no resolvió antes otra función.
- En un nombre de clase compartido con alguna declaración con `extends`, un sitio que ya resolvió otra función la ejecuta también para una instancia que declara su propio `m`.
- Un sitio que no resolvió antes ninguna función puede ejecutar `Clase::m` de otra declaración homónima.
- La repetición de un nombre solo se comprueba al compilar fuentes, no al combinar imágenes compiladas por separado.
- Una recarga no sustituye un módulo con cambios pendientes cuando cambia lo que su imagen dice de una clase que sigue declarando; devuelve `true`, lo notifica por `ReloadError`, y hasta recargarlo conserva lo anterior.
- Dos imágenes compiladas por separado que dan bases distintas a un mismo nombre de clase no se enlazan.
- Una recarga que mueve a otro módulo una clase derivada y le cambia la base falla mientras el módulo que la declaraba tiene cambios pendientes.
- En una imagen compilada antes de esta marca, una instancia que hereda `m` puede ejecutar el método de otra clase del mismo nombre.
- Una instancia de una clase del usuario llamada como un builtin, por ejemplo `EvalError` o `URLSearchParams`, que hereda `m` lanza `TypeError`.
- En una imagen compilada antes de la marca de estáticos, un `static m` de una subclase sustituye al método `m` heredado, también en un sitio que ya ejecutó la base.
- Los métodos no son virtuales en las llamadas tipadas: `b.m()` con `b: Base` ejecuta `Base::m`.
