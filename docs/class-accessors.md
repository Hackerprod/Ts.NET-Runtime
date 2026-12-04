# Accesores de clase (`get` / `set`)

## Cómo funciona

Un accesor de instancia se ejecuta con cualquier tipo estático del receptor: la clase, una interfaz, `any`, una unión, un parámetro de tipo, `o["x"]`, `o[k]`, `?.`, la desestructuración (también con resto y clave computada), `"x" in o`, `+=`, `++`, `--`, `||=`, `&&=`, `??=`, `Object.assign(o, ...)`, `o.f()` cuando `f` es un getter que devuelve una función y las plantillas etiquetadas.

- Un campo propio gana al accesor.
- La clase más cercana que declara el nombre aporta el par completo: redeclarar solo el getter deja la propiedad sin setter.
- Leer una propiedad sin getter da `undefined`; escribir en una sin setter lanza `TypeError: Cannot set property x of #<C> which has only a getter`.
- Una subclase que redeclara un accesor lo sustituye también en los accesos tipados con la clase base, incluidos los de `this` dentro de la base y los de otros módulos.
- Un accesor `abstract` leído o escrito con la clase base ejecuta el de la subclase.
- `||=`, `&&=` y `??=` sobre un miembro o elemento evalúan receptor y clave una vez y solo escriben cuando el operador toma el lado derecho.
- `S["lit"]`, con `S` el nombre de una clase y `lit` un estático declarado o heredado, se compila como `S.lit`.

La VM construye la tabla de accesores con los nombres `Clase::get:x` / `Clase::set:x` de la imagen, marcados con una cadena constante sin uso, y con la tabla de linaje (bytecode v20), que emite todo módulo con una clase derivada ([`member-calls.md`](member-calls.md)). No hay opcode ni versión de imagen nuevos. Los estáticos se llaman `Clase::sget:x` / `Clase::sset:x`. Una recarga que cambia el linaje o las marcas de accesores de un módulo cuya fuente no cambió sustituye también ese módulo.

## Errores de compilación

- Una clase con accesores de instancia, propios o heredados, no puede compartir nombre con otra declaración de clase ni llamarse `Object` o como un `Error` builtin.
- Un accesor no puede compartir nombre con un campo, una propiedad de parámetro o un método de la misma clase o de un ancestro (un campo `abstract` sí puede implementarse con un accesor).

## Límites

- Los accesores estáticos solo se ejecutan escribiendo el nombre de la clase; con la clase como valor `any` o con una clave computada se lee `undefined`.
- Los métodos no son virtuales en las llamadas tipadas: `b.m()` con `b: Base` ejecuta `Base::m`.
- Los builtins leen solo campos propios, así que no ven un getter `valueOf`, `toString`, `toJSON`, `length` o `name`.
- `Error.prototype.toString` y el error sin capturar ignoran los accesores `name` y `message`.
- Los objetos que cruzan al anfitrión llevan solo sus campos propios, y los accesores no se ejecutan.
- Una clase que extiende una base genérica con argumentos (`extends G<number>`) o una expresión de clase por su variable (`extends K`) no hereda sus accesores.
- Cuando varios módulos declaran un mismo nombre con accesores (solo posible para las clases que el enlazador separa por sus tablas de prueba), los accesores declarados con ese nombre no se ejecutan por nombre ni sustituyen a los de la base.
- Si alguna declaración de ese nombre tiene accesores propios, las clases con ese nombre y sus subclases no heredan por nombre los accesores de las bases que quedan por encima de él.
- Si ninguna los tiene, esas clases solo heredan accesores por nombre cuando la compilación emite la tabla de linaje por otra razón, como un `instanceof`.
- La unicidad de nombres se comprueba al compilar fuentes: al combinar imágenes compiladas por separado, o cuando una recarga deja pendiente un módulo cuya fuente también cambió, una clase homónima puede ejecutar accesores de la otra o de la base de la otra.
- Una plantilla etiquetada en un sitio con prueba de miembros lanza `TypeError` si el objeto no es el de la asignación que la prueba nombra.
- En `o.f(args)` con `f` accesor, los argumentos se evalúan antes que el getter.
- `Object.assign`, la clave computada con resto, las plantillas etiquetadas y `o.f()` ejecutan el accesor como re-entrada nativa ([`call-depth.md`](call-depth.md)).
- Una imagen compilada antes de esta función no ejecuta ningún accesor por nombre ni sustituye accesores en accesos tipados hasta recompilarse.
- Una VM anterior que lee la versión de una imagen nueva la carga, no ejecuta accesores por nombre y no avisa.
- Tras una recarga en caliente, un objeto creado antes de que su clase tuviera accesores no los obtiene.
- Una recarga no sustituye un módulo con linaje o marcas pendientes cuya fuente también cambió; devuelve `true` y lo notifica por `ReloadError` después de `ModuleReloaded`.
- `ModuleReloaded` no se emite por los módulos que la recarga sustituye por su linaje o sus marcas.
