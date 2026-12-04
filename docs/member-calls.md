# Llamadas a miembros

## Cómo funciona

Una llamada por nombre (`x.m()` con `x` de tipo interfaz, `any`, unión o parámetro de tipo) ejecuta en cada llamada el método de instancia `m` de la clase del receptor o, si no lo declara, el de su antecesor más cercano que lo declare.

La VM sigue la cadena de una clase mientras cada nombre se declara una sola vez y cada base se puede nombrar; la cadena está completa cuando termina en una clase que no extiende nada o en un `Error` builtin, y entonces una instancia sin `m` en ella no ejecuta el método de otra clase.

Cuando la cadena está incompleta y la parte conocida no tiene `m`, la llamada ejecuta la función `Clase::m` del receptor y, si no existe, la primera función que ese sitio de llamada resolvió antes.

Un campo propio con una función gana al método, y un campo propio con otro valor oculta un método heredado.

Los literales de objeto, arreglos, primitivos y objetos builtin no reutilizan la función de otro receptor.

Los métodos de instancia y los estáticos llevan en la imagen cadenas constantes sin uso, y cada módulo con clases lleva además una función que nadie llama cuyas constantes enumeran sus clases y dicen de cada una si no extiende nada, si su base es la de su fila de linaje, si su base es una clase de la compilación llamada como un `Error` builtin que no extiende ninguno, si su base no se puede nombrar o si su nombre se declara más de una vez, nombran los métodos que un campo de una subclase redeclara y dan la clase base de las expresiones de clase anónimas que extienden una.

Toda clase derivada de nombre único cuya base se puede nombrar, salvo las expresiones de clase anónimas, tiene fila de linaje, así que la imagen de su módulo es de versión 20.

Una clase cuya base es una clase de la compilación llamada como un `Error` builtin que no extiende ninguno no recibe fila por estas listas, que nombran ellas mismas la base: hereda sus métodos sin que la VM la trate como `Error`.

Cuando varias declaraciones de la compilación comparten un nombre de clase y alguna tiene `extends`, incluidas las expresiones de clase anónimas, que se numeran por módulo, los métodos de ese nombre llevan otra cadena constante, y un sitio que ya resolvió una función la conserva para sus instancias.

Una recarga que cambia esas listas, el linaje o las cadenas de nombre compartido en un módulo cuya fuente no cambió sustituye también ese módulo.

## Llamadas tipadas

Una llamada escrita sobre una clase, como `b.m()`, `this.m()` o un tag `` this.t`x` ``, ejecuta el método de la clase del objeto o de su antecesor más cercano que lo redeclare por debajo de la clase que declara el método llamado.

La VM calcula qué métodos se redeclaran a partir de las listas de clases y del linaje de la imagen enlazada, así que una recarga que añade o quita en una subclase la redeclaración de un método cambia también las llamadas de los módulos sin cambios, y una llamada a un método que nadie redeclara no mira el objeto.

Un método `abstract` o declarado `m?()` sin cuerpo no tiene función: su llamada es un CALL con un operando reservado, que ejecuta el accessor o el campo propio del objeto o, si no los tiene, el método de su clase o de su antecesor más cercano que lo declare, y si no hay ninguno lanza `TypeError: m is not a function` sin ejecutar nunca el de otra clase.

Solo se redirigen las llamadas sobre objetos creados por un `new` del script: un objeto del anfitrión o un error que lanza el runtime ejecutan el método declarado aunque su tipo se llame como una subclase, y en un método sin cuerpo no ejecutan el de ninguna clase.

Una recarga que cambia qué llamadas de un módulo cuya fuente no cambió nombran un método sin cuerpo sustituye también ese módulo.

## Campos que redeclaran métodos

Un campo de instancia o una propiedad de parámetro puede redeclarar un método heredado, como en TypeScript: una llamada tipada de ese método sobre un objeto que tiene el campo ejecuta su valor, o lanza `TypeError` si no es una función o es una clase, y sobre un objeto que no lo tiene sigue llamando al método.

El campo solo sustituye al método cuando la VM puede seguir la cadena de la clase del objeto hasta una clase que no extiende nada o un `Error` builtin sin pasar por un nombre repetido, también entre imágenes compiladas por separado; en otro caso la llamada ejecuta el método, porque las clases homónimas comparten constructor.

Un campo declarado sin inicializador, con `!` o con `declare`, no existe en el objeto hasta que se le asigna.

Un método de instancia leído como valor y una flecha o expresión `function` que no es el valor inicial de un `const`, guardados en el campo, se ejecutan como una llamada de script a script.

Un campo o una propiedad de parámetro públicos implementan un método `abstract` solo cuando su tipo escrito es asignable al del método como lo juzga `tsc` en modo estricto, comparando los parámetros en un solo sentido.

El tipo escrito es la anotación o, sin ella, el de un literal o el de una función flecha o `function` con todos sus parámetros anotados, cuyo retorno es el anotado, el del literal que devuelve como expresión o, en otro caso, `unknown`.

Una clase cumple igualmente con un campo así un método de una interfaz, y entonces todos los miembros de la interfaz se comprueban con esta misma regla.

Una sobrecarga en la que la clase cabe por un campo solo se elige si cada otro argumento es del tipo exacto del parámetro, un primitivo para un primitivo o una subclase, o el parámetro es `any` o `unknown`; si la clase no es subtipo del parámetro, como con un campo `any` o sin un miembro opcional, solo se elige cuando no cabe ninguna posterior.

Al comprobar un tipo contra una interfaz, un par de tipos que ya se está comprobando se da por cumplido, como en TypeScript, así que un tipo recursivo no se recorre sin fin.

Una comprobación que necesita más profundidad de la que admite la pila del hilo es un error de compilación (`TS2321`).

Declarar como método un campo heredado que no es `abstract` es un error de compilación (`TS2425`).

### Límites de los campos que redeclaran métodos

- El campo no recibe el objeto como `this` salvo que guarde un método leído como valor.
- El campo se busca después de evaluar los argumentos, y node lee la función antes, así que un argumento que asigna el campo cambia lo que se ejecuta.
- Una función declarada, un método estático, una flecha o expresión `function` que es el valor inicial de un `const` y cualquier otra función guardados en el campo cuentan como re-entrada nativa ([`call-depth.md`](call-depth.md)).
- Sobre una clase cuya cadena pasa por un nombre repetido, la llamada ejecuta el método aunque node ejecute el campo.
- Un campo de una clase que extiende una base genérica con argumentos no sustituye al método de esa base.
- Un nombre que repite una imagen anterior a las listas de clases no se detecta, y una instancia de la clase homónima puede ejecutar el campo de la otra.
- Declarar como método un campo heredado no es un error cuando un nombre de la cadena entre las dos clases se declara o importa más de una vez en el módulo.
- Una clase local con el nombre del alias de una importación se funde con la clase importada, y declarar un método sobre el que hereda de ella puede ser `TS2425`.
- El tipo de un campo que redeclara un método con cuerpo no se comprueba contra la firma del método.
- Un campo estático, `private`, `protected`, `#nombre` o con decoradores no implementa ni cumple un método, aunque `tsc` admita un campo `protected` sobre un método `protected`.
- Un campo escrito con `!` pierde su anotación al analizarse, así que no implementa ni cumple un método.
- Sin anotación no cuentan un valor que no sea un literal o una función, como una referencia a otra función, ni una función genérica o generadora o con un parámetro sin anotar, ni una propiedad de parámetro sin anotación.
- Un campo anotado con un tipo de función cuyo valor inicial no es una función flecha o `function`, como una referencia a otra función, no cuenta.
- El valor devuelto por el cuerpo de una función y lo asignado después al campo solo pasan la comprobación general de asignación, que admite casos que `tsc` rechaza.
- Una función sin anotación de retorno que no devuelve un literal como expresión solo cumple un retorno `void`, `unknown` o `any`, y si es `async` solo uno `void`, `unknown`, `any`, `Promise<unknown>` o `Promise<any>`.
- Los parámetros no se comparan en los dos sentidos ni un tipo de clase por su forma, así que se rechazan campos que `tsc` admite por la bivarianza de los métodos o porque otra clase tiene los mismos miembros.
- No cuentan las firmas con alias de tipo, genéricos distintos de `Array` y `Promise`, parámetros de tipo, tuplas, intersecciones, tipos de objeto anónimos escritos en línea, literales numéricos o parámetros `rest`.
- No cuentan los tipos cuyo nombre se declara o importa más de una vez en el módulo, ni las clases con ese nombre.
- Entre los tipos que el script no declara solo se comparan los primitivos, `Date`, `Uint8Array`, los arreglos y `Promise`, así que no cuentan firmas con `Error`, `Map`, `Set`, `RegExp`, `Record`, `object` o `symbol`.
- Con un campo que cumple un método, la interfaz se rechaza si otro miembro es un accessor, un método genérico, `?`, no público, sobrecargado o con un parámetro sin anotar, o un campo sin tipo escrito.
- Tampoco se cumple así una interfaz con firma de índice o accessors, declarada más de una vez o con un método genérico, sobrecargado o sin retorno o parámetros anotados.
- Los argumentos de tipo se borran en la comprobación general, así que una interfaz recursiva `L<T>` admite como `L<number>` una clase cuyo miembro de tipo `T` es `string`.
- En una imagen compilada antes de que un campo pudiera sustituir a un método, o en una VM anterior a ese cambio, la llamada tipada ejecuta el método.

### Límites de las llamadas tipadas

- Una llamada ejecuta el método declarado, y no el que redefine la clase del objeto, cuando la cadena entre esa clase y la que declara el método llamado pasa por un nombre de clase repetido, una base genérica con argumentos, una expresión de clase anónima o una imagen anterior a las listas de clases.
- Una llamada tipada sobre un objeto que no es instancia de una subclase, como un literal o una instancia de otra clase pasados por `any`, ejecuta el método declarado, salvo una instancia con un campo propio de ese nombre cuando algún campo de una subclase redeclara el método, que ejecuta el campo.
- Un `new` de un `Error` builtin escrito en un módulo que no ve la clase del usuario de ese nombre crea un objeto que las llamadas tipadas tratan como instancia de esa clase.
- Una función asignada por `any` sobre un método con cuerpo, como `(b as any).m = f`, no lo sustituye en una llamada tipada sin `?.` ni spread salvo que algún campo de una subclase redeclare ese método.
- Una asignación a un método a través de un tipo de clase que lo tiene como método, como `this.m = f` o `b.m = f`, se ignora.
- Un método sin cuerpo usado como tag se ejecuta con `this` `undefined`.
- La llamada de un método sin cuerpo sobre una instancia cuyo nombre de clase se repite lanza `TypeError` aunque su clase declare el método.
- La llamada de un método sin cuerpo sobre una instancia de una imagen anterior a las listas de clases ejecuta la función `Clase::m` de su clase o de un antecesor por linaje.
- Una recarga que quita un método de una clase no sustituye los módulos sin cambios que lo llaman sobre esa clase, que lanzan `Function 'Clase::m' not found` hasta recargarlos.
- Un módulo con cambios pendientes que llama a un método que pierde su cuerpo lanza ese mismo error hasta recargarlo.
- Una imagen compilada con listas de clases por un compilador sin operando de `super.m()` redirige el `super.m()` de sus constructores.
- Una VM anterior a la redirección de las llamadas tipadas ejecuta el método declarado.
- Una VM anterior no admite una imagen que llame a un método sin cuerpo, lea como valor un método tipado o de interfaz o use `?.()` o spread sobre un miembro que pueda ser un método, y la rechaza al cargarla o falla al ejecutar el sitio, salvo en los casos del límite siguiente.
- Una VM sin esos operandos que carga la imagen no falla en una lectura por nombre ni en `x.m?.()` o `x["m"]?.()` con `x` de tipo `any` o unión, o `m` declarado como propiedad: el método se lee como `undefined` y la llamada no se hace.

## Métodos como valor

Leer un método de instancia sin llamarlo, con tipo de clase (`b.m`, `this.m`, `b?.m`) o de interfaz, por `any`, como `x["m"]` o al desestructurar, da el miembro propio del objeto con ese nombre o, si no lo tiene, el método de su clase o de su antecesor más cercano que lo declare, y `"m" in x` es verdadero.

Un método `abstract` o `m?()` sin cuerpo se lee como la implementación de la clase del objeto, o `undefined` si ninguna lo implementa.

El valor no lleva receptor: llamado como función se ejecuta con `this` `undefined`, como en node.

Dos lecturas que eligen el mismo método son iguales con `===` y son una sola clave de `Set` y de `Map`.

Una lectura que da el método de la clase del objeto solo consume memoria lógica la primera vez de cada método en un contexto de ejecución.

Un método leído como valor responde su nombre en `name`, y `JSON.stringify` lo omite de un objeto, escribe `null` en un arreglo y no da texto cuando es el valor entero.

Solo los objetos creados por un `new` del script dan su método: en los demás una lectura tipada da el miembro propio o el método declarado.

Una lectura de un método de interfaz da el miembro del receptor; cuando no lo encuentra da `undefined` si el receptor es un objeto literal o una instancia cuya cadena de clases está completa y el nombre no es de los que todo objeto hereda, como `toString`, y en cualquier otro caso da el propio receptor.

Las lecturas por nombre (`x.m` sin método declarado en el tipo, `x["m"]`, la desestructuración e `in`) solo dan métodos en las funciones que la imagen marca con una cadena constante sin uso: las que leen así el nombre de un método de instancia de alguna clase de la compilación, leen por una clave que no es un número o llaman un miembro con `?.()` o spread.

Una función sin la marca lee por nombre solo los campos, así que las imágenes de un compilador anterior se comportan igual, también enlazadas con imágenes nuevas.

Una recarga que cambia qué funciones de un módulo cuya fuente no cambió llevan la marca sustituye también ese módulo.

Una lectura tipada es un LOAD_FUNC del método declarado y un CALL con un operando reservado que recibe el objeto y ese valor, así que una recarga que cambia las redeclaraciones se ve también en los módulos sin cambios.

La lectura de un método de interfaz es un CALL con otro operando reservado que recibe el objeto.

### Límites de los métodos como valor

- Cuando la clase del objeto no declara ni hereda el método en la parte de la cadena que la imagen puede seguir, una lectura tipada da el método declarado y una por nombre da `undefined`.
- Un método sin cuerpo que esa parte no resuelve se lee como un valor que falla al llamarlo.
- Sobre un arreglo, un número, un `Error` builtin u otro valor sin ese miembro, un método de interfaz se lee como el propio receptor, donde node da el método builtin o `undefined`.
- Un método builtin leído a través de una interfaz sobre un `Map`, `Date`, `RegExp` o string falla al llamarlo con `?.()` o spread.
- Una lectura de un miembro declarado con un tipo que el compilador no trata como función, entre ellos `object`, `{}` y las interfaces con firma de llamada, no da el método de una clase.
- Un módulo compilado aparte de la clase que declara el método, sin ningún método de ese nombre en su compilación, lee por nombre solo los campos.
- Un módulo con cambios pendientes conserva sus marcas de lectura hasta recargarlo.
- `k in x` con una clave que no es un literal no ve los métodos.
- Dentro de un getter que resuelve un tag, una lectura tipada da el método declarado.
- Un método separado de su objeto que solo usa `this` para llamar a otro método que no lee `this` se ejecuta, donde node lanza `TypeError`.
- Con `ThrowOnNullishMemberRead` desactivado, un método separado que lee un campo de `this` obtiene `undefined` en vez de lanzar.
- `typeof` de un método `m?()` sin cuerpo responde `"function"` por su tipo estático.
- Las funciones que no son métodos de clase, y los métodos estáticos y `#m`, leídos dos veces son dos claves distintas de `Set` y de `Map`.
- Las funciones que no son métodos leídos como valor siguen sin `name` y `JSON.stringify` las escribe como texto.

## `?.()` y spread sobre métodos

`x.m?.(...)` y `x.m(...xs)`, con `x` de tipo de clase, interfaz, `any`, unión o parámetro de tipo, leen `m` como valor antes de evaluar los argumentos y, si es un método, lo ejecutan con `x` como `this`.

Lo mismo hacen `x["m"](...)`, con o sin `?.` y spread, cuando la clave literal es el nombre de un método de instancia de la compilación, y la llamada de un campo escrita sobre `x.h!` o `(x.h as F)` cuando la compilación tiene métodos de instancia.

Una llamada que no hace nada porque `m` es `undefined` o `null` no evalúa los argumentos.

Un método leído como valor recibe también el objeto cuando está guardado en otro y se llama por nombre como `o.m()`, `o.m?.()` u `o.m(...xs)`, y cuando un objeto `any` se llama por una clave que no es un literal, como `o[k]()`.

Son un CALL con un operando reservado que recibe el objeto, el valor leído y los argumentos o un arreglo con ellos; un método leído así no cuenta como re-entrada nativa ([`call-depth.md`](call-depth.md)).

### Límites de `?.()` y spread

- El método se ejecuta con `this` `undefined` cuando la clase del objeto no lo declara ni lo hereda en la parte de la cadena que la imagen puede seguir.
- `o[k]?.()` sobre un tipo de clase ejecuta el método con `this` `undefined`.
- Un método guardado bajo un nombre que ningún método de la compilación tiene y llamado como `o["cb"]()` se ejecuta con `this` `undefined`.
- Un método guardado en un campo de función de una clase y llamado como `o.cb?.()` u `o.cb(...xs)` se ejecuta con `this` `undefined`.
- Las funciones que no son métodos de clase, como las de un literal de objeto, no reciben el objeto como `this`.
- El número y los tipos de los argumentos de una llamada con spread no se comprueban.

## `super.m()`

En los métodos, accesores, constructor e inicializadores de campo de instancia de una clase derivada, y en sus funciones flecha, `super.m(...)` y `super["m"](...)`, también escritos `super.m!(...)` o `(super.m)(...)`, ejecutan sobre `this` el método de instancia `m` de la clase base escrita o de su antecesor más cercano que lo declare, sea cual sea la clase del objeto y sin mirar sus campos ni los estáticos.

La instrucción nombra la clase base y la VM sube desde ella, así que una recarga que añade o quita `m` en una clase intermedia se ve; si algún nombre de clase entre la base y la que declara `m` se repite en la compilación, la instrucción nombra la que lo declara.

Un antecesor de una imagen sin listas de clases se busca por la función `Clase::m` y por las filas de linaje, y una búsqueda que no encuentra el método lanza `TypeError: super.m is not a function`.

`super.toString()` que llega a un `Error` builtin devuelve `Name: message`.

Una recarga que cambia cómo encuentran su método los `super` de un módulo cuya fuente no cambió sustituye ese módulo.

Mientras algún módulo tiene cambios pendientes, una recarga compila además las fuentes en ejecución y notifica por `ReloadError` cada módulo cuyos `super` no coinciden con esa compilación; la recarga devuelve `true`, y recargar los módulos pendientes los pone al día.

### Límites de `super`

- `super` solo llama a métodos con cuerpo: leer un campo, un accessor o un método como valor, `super.m?.()`, un tag, una clave calculada y asignar a través de `super` son errores de compilación.
- `as` y `satisfies` no pueden envolver el método llamado por `super`, aunque sí el resultado de la llamada.
- Los miembros estáticos no tienen `super`, tampoco para llamar a un estático de la base.
- Llamar por `super` a un método abstracto es un error de compilación (`TS2513`).
- Los miembros de una base genérica con argumentos o de una expresión de clase usada como base no se pueden llamar por `super`.
- Es un error de compilación llamar por `super` cuando una clase entre la base y la que declara el método comparte nombre con otra del mismo módulo.
- Es un error de compilación llamar por `super` cuando dos clases homónimas de un módulo que escriben el `super` extienden clases distintas.
- Es un error de compilación llamar por `super` cuando otra clase con el nombre de la que declara el método tiene uno igual.
- Un `super.m()` anterior a `super()` en un constructor no se detecta y se ejecuta con el objeto sin inicializar.
- `super.toString()` de un `Error` builtin lee `name` y `message` de los campos, no de accesores.
- Al combinar imágenes compiladas por separado, un `super.m()` cuya instrucción nombra la base escrita lanza `TypeError` si se repite algún nombre de clase entre esa base y la que declara `m`, ambas incluidas.
- Una clase que extiende otra declarada más abajo en el archivo no lanza `ReferenceError` como en node, y sus `super.m()` ejecutan el método.
- Un módulo notificado por cambios pendientes conserva sus `super`, que hasta recargar los pendientes pueden ejecutar otro método o lanzar `TypeError`.
- Esa notificación llega también cuando solo cambia la forma de encontrar el método y se ejecutaría el mismo.
- Deshacer la edición pendiente en vez de recargarla deja el módulo notificado como está hasta otra recarga con cambios.
- Si las fuentes en ejecución ya no compilan juntas, se notifican todos los módulos con `super`.
- En una imagen compilada antes de la marca de estáticos, `super.m()` puede ejecutar un `static m` de un antecesor.

## Límites

- La cadena está incompleta para un nombre de clase repetido, una base genérica con argumentos, una expresión de clase usada como base, una expresión de clase anónima que extiende y las clases de una imagen anterior a estas listas.
- En una cadena incompleta, un método heredado lanza `TypeError: m is not a function` si el sitio no ejecutó antes una función que le sirva.
- En una cadena incompleta, una instancia cuya clase no tiene ni hereda `m` ejecuta la función `m` que el sitio resolvió antes, aunque las clases no tengan relación.
- En una cadena incompleta, una clase que hereda `m` ejecuta la primera que el sitio resolvió, que puede no ser la de su base.
- En una cadena incompleta, un estático llamado desde una instancia se ejecuta cuando el sitio no resolvió antes otra función.
- En un nombre de clase compartido con alguna declaración con `extends`, un sitio que ya resolvió otra función la ejecuta también para una instancia que declara su propio `m`.
- Un sitio que no resolvió antes ninguna función puede ejecutar `Clase::m` de otra declaración homónima.
- Una instancia de clase sin `toString` propio ni heredado lanza `TypeError` al llamarlo por nombre, salvo las subclases de `Error`.
- Una instancia de una clase del usuario llamada como un `Error` builtin se trata como `Error` aunque no extienda ninguno, y sus `message` y `cause` no se enumeran.
- Cuando la compilación emite linaje por un `instanceof` o por una subclase de un `Error` builtin, o la clase derivada tiene accessors, las clases que extienden una del usuario llamada así también se tratan como `Error`.
- Un campo propio que no es una función no oculta un método que declara la propia clase del receptor.
- Una instancia de una clase del usuario llamada como un builtin, por ejemplo `EvalError` o `URLSearchParams`, que hereda `m` lanza `TypeError`.
- Al combinar imágenes compiladas por separado, un nombre que ambas declaran deja incompletas sus cadenas, pero sus métodos no llevan la cadena de nombre compartido.
- Dos imágenes compiladas por separado que dan bases distintas a un mismo nombre de clase no se enlazan.
- Una recarga no sustituye un módulo con cambios pendientes cuando cambia lo que su imagen dice de una clase que sigue declarando; devuelve `true`, lo notifica por `ReloadError`, y hasta recargarlo conserva lo anterior.
- Una recarga que mueve a otro módulo una clase derivada y le cambia la base falla mientras el módulo que la declaraba tiene cambios pendientes.
- Dos módulos que intercambian dos clases derivadas cambiando sus bases no se recargan en ningún orden aunque las fuentes sean válidas, hasta una edición intermedia o un reinicio.
- Una recarga fallida no se reintenta sola.
- En una imagen compilada antes de la marca de nombre compartido, una instancia que hereda `m` puede ejecutar el método de otra clase del mismo nombre.
- En una imagen compilada antes de la marca de estáticos, un `static m` de una subclase sustituye al método `m` heredado, también en un sitio que ya ejecutó la base.
- Una VM anterior a las listas de clases carga una imagen nueva sin avisar, las ignora, llama a los miembros como antes y falla al ejecutar un `super.m()`.
- Una VM que lee las listas de clases sin admitir `super.m()` rechaza al cargarla una imagen que lo usa.
