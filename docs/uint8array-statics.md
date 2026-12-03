# `Uint8Array.of` y `Uint8Array.from`

## Comportamiento

- `Uint8Array.of(a, b, ...)` crea un `Uint8Array` con un byte por argumento, convertido como en el constructor (`300` da `44`, `-1` da `255`, `1.9` da `1`).
- `Uint8Array.from(fuente, mapFn?, thisArg?)` devuelve una copia; un `mapFn` que no sea `undefined` ni una función invocable, o una fuente `null` o `undefined`, lanza un `TypeError` capturable, y `mapFn` se comprueba antes de leer la fuente.
- Los arreglos, `Uint8Array`, `Set`, `Map`, cadenas (por puntos de código), generadores síncronos y `URLSearchParams` se recogen enteros antes de la primera llamada a `mapFn`.
- En un objeto con `length`, la longitud se convierte como en el constructor y los índices se leen en vivo.
- Cada elemento se mapea y se convierte a byte antes de mapear el siguiente.
- Los dos estáticos existen solo en `Uint8Array` y en una cadena de alias declarados todos con `const`, no en las instancias; admiten spread, `?.()` y uso como valor.
- `new` sobre `Int8Array`, `Uint16Array`, `Int16Array`, `Uint32Array`, `Int32Array`, `Float16Array`, `Float32Array`, `Float64Array`, `BigInt64Array` o `BigUint64Array` es un error de compilación (`<nombre> is not supported yet: Uint8Array is the only typed array`) cuando no hay una declaración del usuario con ese nombre.

## Límites

- Ese error cubre solo `new`: las anotaciones, interfaces, alias, `| null`, `as` y restricciones genéricas con esos nombres compilan como tipos opacos sin miembros.
- `new` a través de un alias (`type X = Int8Array; new X()`) o de una subclase (`class V extends Float32Array {}; new V()`) sigue compilando.
- Los usos como valor de esos nombres (`Int32Array.of`, `Float32Array.BYTES_PER_ELEMENT`) dan el error de símbolo no definido.
- `instanceof` con esos nombres da el error genérico de `instanceof` sin clase.
- Un estático guardado como valor (`const f = Uint8Array.from`) se ejecuta, mientras que JavaScript lanza `TypeError` al llamarlo sin receptor.
- Si el constructor llega por una variable `let` o `var`, un parámetro o una propiedad, `of` y `from` no existen en él.
- Un alias `const` importado de otro módulo, o inicializado con una expresión distinta del constructor o de otro alias (`Uint8Array as any`, un ternario), no tiene `of` ni `from`.
- Los argumentos con spread se materializan antes de llegar a `of` o `from`, sin las cuotas anteriores.
- Una función como fuente de `from` da un resultado vacío, mientras que JavaScript da tantos ceros como su aridad.
- `Uint8Array["of"]` y `Uint8Array["from"]` son error de compilación (`Index must be numeric`), y `Array["from"]` compila pero da `undefined`.
- `Uint8Array.of<number>` y `Uint8Array.from<number>` son error de compilación, igual que en `Array`.
- Un array-like cuya `length` no cabe en la memoria restante lanza un `RangeError` capturable antes de asignar.
- Cada elemento gasta presupuesto de instrucciones y memoria, y agotarlo no es capturable.
- Un objeto `new String(...)` como fuente se trata como array-like sin `length` y da un resultado vacío.
- `Uint8ClampedArray` es un alias de `Uint8Array` con módulo 256 en lugar de saturación, y no existe como nombre de valor, así que no tiene `of` ni `from`.
- `new Uint8Array(arrayBuffer)` da longitud 0.
- `Uint8Array` no tiene `BYTES_PER_ELEMENT`, `map`, `filter`, `forEach`, `reduce`, `join`, `sort`, `entries` ni `keys`.

## Para el anfitrión

- Un script que construye uno de los otros tipos de array con `new` no compila.
- No hay opcodes ni versión de imagen nuevos: son llamadas con los nombres `Uint8Array::<of>` y `Uint8Array::<from>`, incluidos en `Interpreter.HigherOrderIntrinsicNames`.
- Una VM anterior carga una imagen con esas llamadas y falla al ejecutarlas con un error no capturable.
