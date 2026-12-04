# Cuota de memoria

`VMRuntimeLimits.MaximumMemoryBytes` (64 MB por defecto) es una cuota **por llamada** y **acumulativa**, y **no limita la memoria del proceso**.

## Funcionamiento

- Cada `Invoke` o `InvokeAsync` empieza con el contador a cero, y la inicialización de módulos cuenta en la primera llamada que la ejecuta.
- Lo cargado no se devuelve al quedar sin referencias; al crecer un arreglo solo se carga la diferencia entre el búfer nuevo y el que ya había pagado en la misma llamada.
- Un arreglo cuesta 64 bytes más 8 por posición de capacidad, y 1 más por posición si necesita registrar huecos, salvo el registro con el que nace un literal.
- Un arreglo duplica su capacidad al crecer y, si el doble no cabe, crece un octavo.
- Un arreglo conservado entre llamadas paga el búfer nuevo completo la primera vez que crece en una llamada.
- Un arreglo creado por el host se carga desde que el script lo modifica y crece.
- El host puede añadir elementos a un arreglo del script entre llamadas sin que se le rechace.
- `Array.from`, el spread y el resto comprueban la cuota antes de construir y cargan además 24 bytes más 2 por unidad de cada cadena de un carácter y 80 por cada entrada de un `Map`.
- `Array.from`, el spread y el resto de arreglo cuentan una instrucción por elemento.
- `for...of` sobre un arreglo, cadena, `Set`, `Map` o `Uint8Array` exige que su copia quepa, pero no la carga; sobre un array-like la carga y cuenta sus instrucciones.
- El spread, el resto y `for...of` leen la `length` de un array-like como `Array.from`: una cadena numérica cuenta y un valor mayor que el máximo de un arreglo de .NET lanza `RangeError`.
- El texto de un arreglo en un mensaje de `Error`, en `String(...)`, en una URI o en una expresión regular y el texto de un `Uint8Array` se rechazan si no caben en lo que queda de cuota.
- La clave en el `TypeError` de una lectura o escritura sobre `null` o `undefined` se corta a 1024 caracteres.
- El mensaje de una excepción que lanza un `Uint8Array` contiene como máximo sus primeros 16 384 bytes.
- Superar la cuota lanza en el host una `InvalidOperationException` (`Memory limit exceeded ...`) que el script no puede capturar.
- Lo que el script escribió antes del rechazo se conserva, y la llamada siguiente puede usar el mismo runtime.
- Algunos límites propios de URI y `URLSearchParams` lanzan, en cambio, un `RangeError` capturable.

## Límites

- El estado que sobrevive entre llamadas no cuenta en la cuota de las siguientes.
- La mayoría de las cadenas que el script crea y conserva no se cargan.
- `new Array(n)` y las nativas que copian arreglos, como `concat`, `map`, `flat` o `slice`, no cargan su resultado.
- `join` y `JSON.stringify` no comprueban el tamaño de su resultado antes de construirlo, salvo los `Uint8Array` de un `join`.
- Los bytes de `new Uint8Array` y de sus copias no se cargan.
- El marco de cada generador no se carga.
- Las entradas de `Map` y `Set` y las claves copiadas entre objetos no se cargan de forma completa.
- Cada clave de objeto y cada valor encajado ocupan en .NET más de lo que el contador estima.
- La copia que `for...of` hace de una colección puede quedar retenida una vez por cada llamada recursiva sin sumar al contador.
- La conversión que hace el host de un valor, dentro o fuera de una llamada, puede ocupar más memoria que la cuota.
- El contador es uno por intérprete, así que las llamadas reentrantes o simultáneas sobre el mismo runtime lo reinician y lo comparten.
- Quien necesite acotar la memoria del proceso debe imponer además un límite al propio proceso.
