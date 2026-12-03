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
| `new B()` / `new B("s")` con `A(x: number)` | errores de aridad y de tipo |
| `new B({ a: 1 })` con `A(p: P)` | el literal se tipa por el parámetro reenviado |

También funciona con la base declarada después, entre módulos y con `new f(3)` sobre un valor de clase. Orden de ejecución, como en JavaScript: inicializadores de A, cuerpo del constructor de A, inicializadores de B, inicializadores de C. Los parámetros reenviados conservan nombre, tipo, valor por defecto y opcionalidad de la base, así que los diagnósticos dicen `parameter 'x'`.

## Diseño

Sin cambios en el IR ni en la VM. `Binder.PreDeclareImplicitConstructors` registra, tras la predeclaración de miembros y antes de ligar cuerpos, el constructor implícito de cada clase sin constructor propio (primero la base, de modo recursivo), de modo que `new B(..)` y una clase derivada declarada antes que su base ven el mismo constructor sea cual sea el orden de declaración. El ligado del cuerpo añade después la función `B::.ctor` real con los mismos parámetros. `BindNew` toma tipos esperados y aridad de `InheritedConstructor`, no solo de `Constructor`.

## Bytecode

El bytecode es idéntico cuando ninguna clase derivada sin constructor tiene un ancestro con constructor. En los demás casos gana una función `B::.ctor`, visible en el desensamblado y en las claves de perfil. Las imágenes antiguas cargan.

## Errores de compilación

- Aridad o tipo incorrectos en `new B(..)` de una clase sin constructor propio.
- `new B(E.Y)` con un parámetro de enum reenviado y `new B(...xs)` con spread: se rechazan igual que `new A(E.Y)` y `new A(...xs)`.
- Un literal de objeto en un parámetro de tipo clase (`new B({ ... })` con `A(p: Box)`) se rechaza igual que en `A`.
- Base con parámetro resto sin constructor propio en la derivada: `Class 'B' needs an explicit constructor: the base constructor has a rest parameter` (una clase `C extends B` posterior da además un segundo error en cascada). `super(...resto)` no está soportado, ni siquiera en constructores explícitos. No se aplica a la familia `Error`.
- Dos módulos con una clase derivada sin constructor del mismo nombre (pública o privada): el `B::.ctor` sintetizado cuenta como miembro y `DuplicateClassValidator` los rechaza, como a cualquier clase del mismo nombre con miembros (dos `Config::.ctor` del mismo nombre se enlazarían a uno solo).

## Límites

- Los argumentos sobrantes más allá de la lista de parámetros de la base no se reenvían (JavaScript sí; TypeScript los rechaza).
- Bases genéricas: los tipos reenviados son los `T` sin sustituir (`new B<string>(5)` se acepta); `class B extends A<string> {}` tiene problemas de acceso a miembros.
- Los constructores `protected`/`private` y los decoradores de la base no tienen tratamiento especial. Los constructores de clases del anfitrión no se tocan (solo ancestros de script).
- `super(...xs)` con spread no está soportado.
