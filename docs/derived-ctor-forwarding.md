# Clase derivada sin constructor propio

Una clase derivada sin constructor propio reenvía sus argumentos al constructor del ancestro, como el constructor implícito de TypeScript. Sin cambio de versión de imagen.

## Comportamiento

El binder sintetiza `constructor(...parámetros de la base) { super(...); <inicializadores> }` para toda clase derivada sin constructor propio cuyo ancestro (el más cercano que lo declare) tiene constructor; es la misma síntesis que ya se aplica a la familia `Error`.

| Caso | Resultado |
|---|---|
| `class A { constructor(public x: number) {} } class B extends A {}`, `new B(5).x` | `5` |
| `class A { x = 1 } class B extends A {}`, `new B().x` | `1` (se ejecutan los inicializadores de la base) |
| `class B extends A { z = 3 }`, `new B(5)` | `5` (se ejecuta el constructor de `A`, luego el inicializador de `B`) |
| `C extends B extends A`, todas sin constructor, `new C(1)` | `1,7,3` |
| `C extends B` (B sin constructor) con `constructor(n) { super(n + 1); }` | `2` |
| `class A { constructor(...xs: number[]) {} } class B extends A {}`, `new B(1, 2)` | el constructor implícito reenvía el resto desplegado, `super(...xs)` |
| `new B()` / `new B("s")` con `A(x: number)` | errores de aridad y de tipo |
| `new B({ a: 1 })` con `A(p: P)` | el literal se tipa por el parámetro reenviado |

También funciona con la base declarada después, entre módulos y con `new f(3)` sobre un valor de clase. Orden de ejecución, como en JavaScript: inicializadores de A, cuerpo del constructor de A, inicializadores de B, inicializadores de C. Los parámetros reenviados conservan nombre, tipo, valor por defecto y opcionalidad de la base, así que los diagnósticos dicen `parameter 'x'`.

## Campos y propiedades de parámetro

En una clase derivada, justo al volver `super()` se asignan las propiedades de parámetro en orden de parámetro y después se ejecutan los inicializadores de campo en orden de declaración, como en una clase sin `extends` y en el JavaScript que emite tsc para ES2020, así que un inicializador puede leer una propiedad de parámetro.

Las sentencias anteriores a `super()` se ejecutan antes que todos ellos, y lo que el constructor base escribe en esos miembros, también desde un método redefinido, queda sobrescrito.

### Límites de los campos y propiedades de parámetro

- En una clase derivada con inicializadores de campo o propiedades de parámetro es un error de compilación que `super(...)` no sea una única llamada escrita como sentencia del propio cuerpo del constructor, o que haya un `return` antes de ella.
- Un uso de `this` anterior a `super()` no se detecta y ve el objeto sin esos miembros.
- Un constructor derivado sin `super()` no es un error y ejecuta las propiedades de parámetro y los inicializadores al empezar el cuerpo.
- Con `useDefineForClassFields`, el valor por defecto desde ES2022, y en node los campos difieren: los inicializadores corren antes de asignar las propiedades de parámetro y un campo declarado sin inicializador se define como `undefined` al volver `super()`, aunque el constructor base lo haya escrito.
- Una imagen compilada por un compilador anterior conserva el orden con el que se compiló.

## `super()` hacia una base sin constructor

Una base sin constructor propio ni heredado y sin inicializadores de instancia no tiene función `A::.ctor`, y `super(...)` hacia ella evalúa sus argumentos y no ejecuta nada.

La VM lo decide en cada llamada con las listas de clases de la imagen (ver [`member-calls.md`](member-calls.md)): sube por la cadena desde la base escrita, ejecuta el primer constructor que encuentre y no hace nada cuando la cadena termina en una clase que no extiende nada, así que el bytecode del `super()` no depende de que la base tenga constructor.

Una recarga que cambia los constructores de un módulo cuya fuente no cambió, sus parámetros o los constructores base a los que llaman, sustituye también ese módulo.

Mientras algún módulo tiene cambios pendientes, una recarga notifica por `ReloadError` cada módulo con clases que heredan de otro módulo cuyos constructores no coinciden con la compilación de las fuentes en ejecución, o, si estas ya no compilan juntas, cada uno de esos módulos que está pendiente o hereda de uno que lo está.

## `super(...xs)`

`super(...)` admite argumentos desplegados, solos o mezclados con otros, con la misma búsqueda de constructor que `super()`: bases con constructor propio o heredado, bases sin constructor, parámetros resto y los `Error` builtin.

Es un CALL con un operando reservado que nombra el constructor y pasa el receptor y un arreglo con los argumentos.

### Límites de `super(...xs)`

- El número y los tipos de los argumentos de una llamada con spread no se comprueban, que `tsc` rechaza (`TS2556`) cuando no van a una tupla o a un parámetro resto.
- Dos módulos con una subclase de `Error` del mismo nombre exigen que su `super` pase un literal o un parámetro, así que con spread es un error de compilación.
- Una VM anterior rechaza al cargarla una imagen que usa `super(...xs)`, o falla al ejecutarlo si además es anterior a las listas de clases.

## Diseño

El reenvío no cambia el IR ni la VM. `Binder.PreDeclareImplicitConstructors` registra, tras la predeclaración de miembros y antes de ligar cuerpos, el constructor implícito de cada clase sin constructor propio (primero la base, de modo recursivo), de modo que `new B(..)` y una clase derivada declarada antes que su base ven el mismo constructor sea cual sea el orden de declaración. El ligado del cuerpo añade después la función `B::.ctor` real con los mismos parámetros. `BindNew` toma tipos esperados y aridad de `InheritedConstructor`, no solo de `Constructor`.

## Bytecode

El bytecode es idéntico cuando ninguna clase derivada sin constructor tiene un ancestro con constructor. En los demás casos gana una función `B::.ctor`, visible en el desensamblado y en las claves de perfil. Las imágenes antiguas cargan.

## Errores de compilación

- Aridad o tipo incorrectos en `new B(..)` de una clase sin constructor propio.
- `new B(E.Y)` con un parámetro de enum reenviado y `new B(...xs)` con spread: se rechazan igual que `new A(E.Y)` y `new A(...xs)`.
- Un literal de objeto en un parámetro de tipo clase (`new B({ ... })` con `A(p: Box)`) se rechaza igual que en `A`.
- Dos módulos con una clase derivada sin constructor del mismo nombre (pública o privada): el `B::.ctor` sintetizado cuenta como miembro y `DuplicateClassValidator` los rechaza, como a cualquier clase del mismo nombre con miembros (dos `Config::.ctor` del mismo nombre se enlazarían a uno solo).

## Límites

- Los argumentos sobrantes más allá de la lista de parámetros de la base no se reenvían (JavaScript sí; TypeScript los rechaza).
- Bases genéricas: los tipos reenviados son los `T` sin sustituir (`new B<string>(5)` se acepta); `class B extends A<string> {}` tiene problemas de acceso a miembros.
- Los constructores `protected`/`private` y los decoradores de la base no tienen tratamiento especial. Los constructores de clases del anfitrión no se tocan (solo ancestros de script).
- `super()` hacia una base sin constructor lanza `Function 'A::.ctor' not found` cuando el nombre de la base o de un antecesor sin constructor se declara más de una vez en la compilación.
- `super()` hacia una base sin constructor lanza ese mismo error cuando la cadena pasa por una base genérica con argumentos.
- `super()` hacia una base sin constructor de una imagen anterior a las listas de clases lanza ese mismo error.
- Una clase que extiende otra declarada más abajo en el archivo no lanza `ReferenceError` en su `super()` como en node.
- Un módulo notificado por cambios pendientes conserva sus constructores, así que hasta recargar los pendientes `new` puede no ejecutar el constructor de una base.
