# RT-62: clase derivada sin constructor propio

Cambio visible para los programas TypeScript. Cambia el bytecode de las clases derivadas sin constructor cuyo ancestro declara uno (ver "Bytecode") y añade errores de compilación. Sin cambio de versión de imagen.

## Qué cambia

`class B extends A {}` no tenía constructor propio y `new B(5)` se compilaba a `NewObject "B"`: la VM busca `B::.ctor`, no lo encuentra y descarta los argumentos en silencio. El constructor de `A` no se ejecutaba nunca. Ahora el binder sintetiza el constructor implícito de TypeScript, `constructor(...parámetros de la base) { super(...); <inicializadores> }`, para toda clase derivada sin constructor propio cuyo ancestro (el más cercano que lo declare) tiene constructor. Es la misma síntesis que RT-12b hacía solo para la familia `Error`.

| Caso | Antes | Ahora |
|---|---|---|
| `class A { constructor(public x: number) {} } class B extends A {}`, `new B(5).x` | `undefined` | `5` |
| `class A { x = 1 } class B extends A {}`, `new B().x` | `undefined` (los inicializadores de la base se perdían) | `1` |
| `class B extends A { z = 3 }` (Z-D3), `new B(5)` | error «Expected 0 argument(s) but got 1» | `5` |
| `C extends B extends A`, todas sin constructor, `new C(1)` | `undefined` en los tres | `1,7,3` |
| `C extends B` (B sin constructor) con `constructor(n) { super(n + 1); }` | error de ejecución «Function 'B::.ctor' not found» | `2` |
| clase base abstracta con constructor | `undefined` | valor recibido |
| `new B()` / `new B("s")` con `A(x: number)` | sin error | errores de aridad y de tipo |
| `new B({ a: 1 })` con `A(p: P)` | error de ejecución (el literal sin tipo esperado, RT-59) | literal tipado por el parámetro reenviado |
| `class B extends A { x = 1 }` con `A` con constructor | el constructor de `A` **no** se ejecutaba (Z-D3) | se ejecuta, y después el inicializador de `B` |

Orden de ejecución, como en JavaScript: inicializadores de A, cuerpo del constructor de A, inicializadores de B, inicializadores de C. Los parámetros reenviados conservan nombre, tipo, valor por defecto y opcionalidad de la base, así que los diagnósticos dicen `parameter 'x'`.

## Diseño

Sin cambios en el IR ni en la VM. `Binder.PreDeclareImplicitConstructors` registra, tras la predeclaración de miembros y antes de ligar cuerpos, el constructor implícito de cada clase sin constructor propio (primero la base, de modo recursivo). Así `new B(..)` y una clase derivada declarada antes que su base ven el mismo constructor sea cual sea el orden de declaración (`class C extends B {}; class B extends A { x = 1 }; class A { y = 2 }` da `1,2`; sin esta pasada, `y` se perdía cuando la base declarada después solo tenía inicializadores). El ligado del cuerpo de la clase añade después la función `B::.ctor` real con los mismos parámetros. `BindNew` toma tipos esperados y aridad de `InheritedConstructor`, no solo de `Constructor`.

## Bytecode

No es cierto que los programas existentes compilen a bytecode idéntico. Es idéntico cuando ninguna clase derivada sin constructor tiene un ancestro con constructor (`GC/570`, 25 módulos, y `samples`/`templates`, con el mismo hash). Cambia, con una función `B::.ctor` más, en `class A { constructor() {} } class B extends A {}`, y en `class B extends A { g = 2 }` (los inicializadores de la base ahora se ejecutan). La función aparece en el desensamblado y en las claves de perfil. Las imágenes antiguas cargan; el hash por código fuente de la recarga en caliente no cambia.

## Errores de compilación nuevos (programas que antes compilaban)

- Aridad o tipo incorrectos en `new B(..)` de una clase sin constructor propio (antes se descartaban en silencio; las clases Z-D3 ya daban el error de aridad).
- `new B(E.Y)` con un parámetro de enum reenviado, y `new B(...xs)` con spread: se rechazan igual que `new A(E.Y)` y `new A(...xs)` (limitaciones previas, ahora visibles también en la clase derivada).
- Un literal de objeto en un parámetro de tipo clase (`new B({ ... })` con `A(p: Box)`) se rechaza igual que en `A`.
- Base con parámetro resto sin constructor propio en la derivada: `Class 'B' needs an explicit constructor: the base constructor has a rest parameter`. `super(...resto)` no está soportado (ni siquiera en constructores explícitos), así que reenviar el arreglo como un solo argumento daría resultados incorrectos. Una clase `C extends B` posterior da además un segundo error en cascada, porque `B` ya tiene el constructor reenviado. No se aplica a la familia `Error`: `class F extends Error { constructor(...a: string[]) {...} } class G extends F {}` compila como antes.
- Dos módulos con una clase derivada sin constructor del mismo nombre (`class Config extends Base {}` en ambos, pública o privada): el `B::.ctor` sintetizado cuenta como miembro y `DuplicateClassValidator` (RT-30) los rechaza, como a cualquier clase del mismo nombre con miembros. Antes se aceptaban con el constructor sin ejecutar (valores incorrectos). No se exime: medido, dos `Config::.ctor` del mismo nombre se enlazan a uno solo y `new Config(n).v` da `undefined` en ambos módulos. Fijado por `SameNamedConstructorLessDerivedClassesInTwoModulesAreRejectedLikeAnyOtherSameNamedClass`; se resolverá con RT-30b.

## Límites

- Argumentos sobrantes más allá de la lista de parámetros de la base no se reenvían (JavaScript sí; TypeScript los rechaza).
- Bases genéricas: los tipos reenviados son los `T` sin sustituir (`new B<string>(5)` se acepta); `class B extends A<string> {}` ya tenía problemas de acceso a miembros independientes de este cambio.
- Constructores `protected`/`private` y decoradores de la base no tienen tratamiento especial. Los constructores de clases del anfitrión no se tocan (solo ancestros de script con constructor).
- `super(...xs)` con spread: ticket aparte; necesita una opcode o llamada marcada nueva y subir la imagen a 23.
- Sin cambio en la familia `Error` (carril GC-15, `_errorOwners`): su síntesis RT-12b se conserva tal cual.
