# Límites, cancelación y fallos de inicialización

## Límites del anfitrión

- No hay límite de instrucciones ni de memoria por defecto (`VMRuntimeLimits.Unlimited`); la cuota opcional se describe en [`memory-quota.md`](memory-quota.md).
- `ExecutionTimeout` vale 30 s por defecto y `Timeout.InfiniteTimeSpan` lo desactiva.
- La profundidad de llamadas sigue limitada ([`call-depth.md`](call-depth.md)).
- `DOTNET_GCHeapHardLimit` (bytes en hexadecimal) o `System.GC.HeapHardLimit` limitan el montón de todo el proceso .NET, incluido lo que reserva el anfitrión, y agotarlo lanza `OutOfMemoryException` (o el `RangeError` de reserva única de la tabla).

## Cancelación

```csharp
await runtime.InvokeAsync<string>("app", "main", token, argumento);
runtime.Invoke("main", args, token);
runtime.InvokeWithLease("main", args, token);
handle.Invoke(token, args);
using var context = interpreter.CreateContext(token); // también CreateContext(globals, token)
```

- La cancelación llega al anfitrión como `OperationCanceledException` con su propio token en las llamadas del runtime.
- Un token ya cancelado detiene la llamada antes de ejecutar nada.
- Agotar `ExecutionTimeout` lanza también una `OperationCanceledException`.
- El `try/catch/finally` del script no captura la cancelación, el tiempo, la cuota ni el límite de instrucciones, y sus `finally` no se ejecutan.
- La recursión que la cuota no deja crecer y algunos límites de URI lanzan en cambio un `RangeError` capturable.
- Un contexto creado con un token debe liberarse, porque hasta entonces sigue registrado en él.

## Tamaños que no se pueden construir

Con o sin cuota, el script recibe un `RangeError` capturable:

| Caso | Mensaje |
| --- | --- |
| Cadena de más de 1 073 741 791 caracteres | `Invalid string length` |
| Arreglo de más posiciones que el máximo de .NET | `Invalid array length` |
| `BigInt` de más de 2^30 bits por desplazamiento a la izquierda, `asIntN` o `asUintN` | `Maximum BigInt size exceeded` |
| Reserva única muy grande que .NET rechaza | `Array buffer allocation failed` |

## Fallo de la inicialización de módulos

- Cualquier excepción que escape de la inicialización (cuota, instrucciones, tiempo, cancelación, error del script o del anfitrión) deja la generación inutilizable y sus inicializadores no se repiten.
- La llamada que falla recibe la excepción original, y las siguientes una `TypeSharpModuleInitializationException` (`InitializerName`, `GenerationId`) con ella en `InnerException`.
- `TypeSharpRuntime.IsReusable` es `false` mientras la generación activa haya fallado, e `InitializationFailure` guarda la excepción original.
- Sin recarga en caliente, el anfitrión debe descartar el runtime y construir otro.
- Con recarga en caliente, recargar fuentes cambiadas o volver con `RollbackAsync` a una generación que no falló lo recupera.
- Una generación fallida no es destino de `RollbackAsync` ni origen de migraciones.
- Un `ExecutionContext` propio cuya inicialización falló rechaza las ejecuciones siguientes.

## Estado tras una interrupción

- Una llamada interrumpida conserva lo que el script y el anfitrión ya hicieron; no hay reversión.
- Un generador interrumpido mientras se ejecutaba queda cerrado.
- Tras un `OutOfMemoryException` conviene descartar el runtime.

## Límites

- Una llamada al anfitrión no se interrumpe, y las funciones del anfitrión no reciben el token.
- Una tarea del anfitrión que el script espera sigue en marcha después de cancelar la espera.
- Una operación única de .NET no se interrumpe, por ejemplo ordenar claves, buscar en un texto, operar con un `BigInt`, convertir el resultado o compilar.
- Una coincidencia de expresión regular no se interrumpe y está acotada por su propio tiempo máximo.
- `ImportAsync`, `BuildAsync` y la compilación no admiten cancelación, y la de `ReloadAsync` solo cubre la lectura del fuente.
- Una llamada que una función del anfitrión hace desde un script no hereda el token de la llamada exterior.
- Un `Invoke` síncrono que devuelve una promesa pendiente deja de estar cubierto al volver.
- Sin cuota, un array-like con una `length` enorme pero admitida se reserva entero y puede paginar la máquina si no hay un límite del proceso.
- Algunas operaciones que superan los tamaños de la tabla, como `replace`, `split`, `URLSearchParams`, las mayúsculas o el producto de `BigInt`, pueden lanzar una excepción de .NET.
- Un contexto nuevo sobre los mismos globales que uno cuya inicialización falló no está protegido.
