# Profundidad de llamadas: `RangeError: Maximum call stack size exceeded`

## Cómo funciona

Una recursión que supera el límite lanza un `RangeError` de script con el mensaje `Maximum call stack size exceeded`. Es un error normal del lenguaje: `try/catch` lo captura, `e instanceof RangeError` es `true`, los `finally` de los marcos que se desenrollan se ejecutan, y sin capturar llega al anfitrión como `TypeSharpScriptException` con `ScriptClassName == "RangeError"` (sigue siendo una `InvalidOperationException`). Después de capturarlo el programa sigue ejecutándose con normalidad.

Hay dos contadores y una comprobación de la pila real, todos en el punto único donde se apila un marco:

- **Marcos totales** (`VMRuntimeLimits.MaximumRecursionDepth`, por defecto 10 000): marcos de script vivos a la vez en una ejecución.
- **Re-entrada nativa** (`VMRuntimeLimits.MaximumNativeReentryDepth`, por defecto 1024): marcos anidados en la pila de C#, es decir, los que entran desde código nativo en lugar de por una llamada de script a script.
- **Pila real**: cada marco anidado en C# comprueba con `RuntimeHelpers.TryEnsureSufficientExecutionStack` que queda pila suficiente y, si no, lanza el mismo `RangeError`; así un hilo pequeño del anfitrión nunca llega al desbordamiento del CLR.

Una llamada de script a script (`Call` y `CallVirt` a una función gestionada, también `async`) no recurre en C#: el intérprete cambia al marco del llamado y sigue en la misma activación, de modo que solo cuesta montón (unos 2,5 KB por marco) y 10 000 marcos caben en un hilo de 1 MB. Una excepción desenrolla esos marcos hasta el manejador más interno sin recursión de C#.

Entran por código nativo, y por tanto cuentan como re-entrada, los callbacks de `Array` (`map`, `reduce`, `forEach`, `sort`...), los constructores, los generadores, las funciones guardadas en propiedades de objetos (`o.m()` con `o = { m() {} }`) y los accesores que ejecutan `Object.assign`, la clave computada con resto, las plantillas etiquetadas y `o.f()` ([`class-accessors.md`](class-accessors.md)).

El límite no cambia el bytecode ni la imagen: vale igual para código compilado desde fuente, imágenes cargadas y generaciones recargadas.

## Configuración

```csharp
var runtime = await new TypeSharpRuntimeBuilder()
    .AddSourceDirectory("scripts")
    .MaximumCallStackDepth(2_000)                       // marcos totales
    .ConfigureLimits(l => l.MaximumNativeReentryDepth = 256)
    .BuildAsync();
```

- `MaximumCallStackDepth(int)` del builder y `VMRuntimeLimits.MaximumRecursionDepth` son el mismo límite, y se lee en cada llamada.
- Un valor menor que 1 lanza `ArgumentOutOfRangeException`, en el builder y en ambas propiedades.
- `HostStackSafetyFrameLimit` queda como alias `[Obsolete]` de `MaximumNativeReentryDepth` y ya no limita las llamadas de script a script.
- Cada invocación desde el anfitrión (`InvokeAsync`) empieza con contadores a cero, también la que una función del anfitrión hace desde un script en ejecución, así que esa cadena solo la limita la pila real.

## Límites

- La recursión directa, de métodos, de funciones flecha y de métodos estáticos no depende del tamaño de pila del hilo: solo la limitan `MaximumRecursionDepth` y la memoria.
- La recursión a través de constructores, generadores, accesores ejecutados desde código nativo, callbacks de `Array` y métodos de literales de objeto la limitan `MaximumNativeReentryDepth` y la pila del hilo, y no es independiente del tamaño de esa pila: un hilo pequeño alcanza menos niveles.
- Una compilación Debug necesita varias veces más pila por nivel de re-entrada nativa que una Release.
- Superada la pila real, la re-entrada nativa lanza `RangeError` aunque `MaximumNativeReentryDepth` no se haya alcanzado, por lo que ese contador solo recorta una profundidad que la pila ya permite.
- Si hay cuota de memoria, cada marco se carga contra ella (unos 2,5 KB) al apilarse, la comprobación se hace cada 32 marcos y la recursión termina con el mismo `RangeError` cuando no alcanza para otro marco; un anfitrión que sube `MaximumRecursionDepth` debe dimensionar también la cuota.
- `JSON.stringify` admite 1000 niveles de anidamiento, menos en un hilo con poca pila, y el exceso es siempre un `RangeError` (`Maximum JSON serialization depth exceeded`).
- `JSON.parse` admite 64 niveles, y el exceso es un `RangeError` (`JSON.parse exceeds supported limits`).
- El `Marshaller` admite 128 niveles de objetos del anfitrión y rechaza un ciclo (`Converting circular host object graph`) o un exceso con un `RangeError`.
- La recursión del pipeline de compilación (parser, binder y emisor) tiene su propio límite de anidamiento, que esta guarda no cubre.
- Un ciclo en `JSON.stringify` y un `RegexMatchTimeoutException` siguen siendo excepciones del anfitrión que el `try/catch` del script no captura.
- Agotar el tiempo de ejecución, o `MaximumInstructions` si el anfitrión lo fija (no hay límite por defecto), es una `OperationCanceledException` o una `InvalidOperationException("Execution limit exceeded")`, no un `RangeError`.
