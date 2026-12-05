# Entrega RT-114: cambios que rompen compatibilidad

El funcionamiento y sus límites están en [`ejecucion-interrumpida.md`](ejecucion-interrumpida.md).

- Ya no hay límite de memoria ni de instrucciones por defecto, tampoco en `new TsHeap()` ni en la CLI; quien dependía de ellos debe fijarlos.
- Un error durante la inicialización de módulos inutiliza la generación, también un error del script o del anfitrión; el anfitrión debe comprobar `IsReusable` cuando una llamada falla y descartar el runtime.
- `InvokeAsync(modulo, funcion, token)` interpreta el token como cancelación, y un token entre los argumentos del script lanza `ArgumentException`.
- Una llamada que pase `default` en la posición del token debe escribir el tipo, y buscar `InvokeAsync` por reflexión solo por nombre es ambiguo.
- Los tamaños imposibles lanzan un `RangeError` de script donde antes salía una excepción de .NET.
- Un generador interrumpido queda cerrado, y `sort` ya no envuelve una cancelación ni el límite de instrucciones.
