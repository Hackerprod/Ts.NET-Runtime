# Traspaso de Ts.NET Runtime

El trabajo pendiente está en [`ROADMAP.md`](ROADMAP.md#pendientes-abiertos) y sus repros en [`docs/repros-pendientes.md`](docs/repros-pendientes.md).

## Compilar y probar

- Se clona con `git clone -c core.autocrlf=false`, porque hay fixtures con hash.
- `dotnet build TypeSharp.sln -c Release` compila las librerías para `net8.0` y `net9.0`.
- Las pruebas apuntan a `net9.0` y sobre .NET 10 se ejecutan con roll-forward:

```bash
DOTNET_ROLL_FORWARD=Major dotnet test tests/TypeSharp.Syntax.Tests -c Release
DOTNET_ROLL_FORWARD=Major dotnet test tests/TypeSharp.VM.Tests -c Release
DOTNET_ROLL_FORWARD=Major dotnet test tests/TypeSharp.Tests -c Release
```

- La variante `net8.0` añade `-p:TargetFramework=net8.0` a cada orden y no necesita roll-forward.
- La línea base, igual en las dos variantes, es la siguiente, y todos los fallos son pruebas de zona horaria local de `NativeDate`:

| Proyecto | Correctas | Fallidas | Omitidas |
| --- | --- | --- | --- |
| Syntax | 362 | 0 | 0 |
| VM | 3074 | 3 | 0 |
| Tests | 4579 | 4 | 2 |

## Estado y versión fijada

- El motor de `origin/main` es `76663df`, y la rama `handoff` le añade solo documentación.
- El servidor SKYNET compila el submódulo `external/Ts.NET-Runtime`, fijado en `0975bff`.
- Actualizar el submódulo exige leer [`docs/entrega-rt114.md`](docs/entrega-rt114.md).
- En la misma actualización, `GameCoordinatorScriptPlugin` debe comprobar `IsReusable` cuando una llamada falla y descartar el runtime, o un fallo de inicialización se repite en cada mensaje y `tick`.
- Antes de actualizarlo queda la validación RT-126.
- El análisis de los tipos utilitarios está aparcado en [`docs/utility-types-pendiente.md`](docs/utility-types-pendiente.md).

## Qué no romper

- Las imágenes de bytecode anteriores deben seguir cargando, y un opcode, operando o sección nueva solo sube la versión de las imágenes que lo usan.
- Los módulos de producción de `SKYNET server/GC/570` deben compilar a imágenes de módulo idénticas byte a byte antes y después de un cambio que no pretenda alterar su código.
- Esa comparación se hace sobre una copia y desde la misma ruta, porque la imagen incluye rutas.
- La imagen enlazada puede diferir entre procesos solo en el orden de las funciones (RT-128).
- La documentación explica cómo funciona algo y sus límites, una frase por límite, sin narrar pruebas, cifras de ejecuciones ni historia de tickets; las excepciones son los repros y la línea base de este archivo.
- La documentación se escribe en español, salvo `README.md`, en inglés.

## Git

- Autor y committer: `Hackerprod <hackerprodlive@gmail.com>`.
- Los mensajes no llevan líneas de atribución.
- Fines de línea LF, y `git diff --check` limpio antes de cada commit.
- `main` solo avanza por fast-forward y nunca se fuerza un push.

## Huecos que reporta SKYNET

- Cada hueco llega como entrada mínima, salida esperada (`node`/`tsc`) y salida obtenida.
- Se corrige en el motor, sin rodeos en el TypeScript de SKYNET ni en el C# del host.
- `SKYNET server/GC/570/node_modules` trae TypeScript 5.9.3 para obtener la salida esperada, y ese repositorio se lee sin modificarlo.

## Seguridad en una máquina con poca memoria

- El runtime no tiene cuota de memoria ni de instrucciones por defecto, y un script como `Uint8Array.from({ length: 3000000000 })` puede dejar colgada la máquina.
- Todo proceso de sondeo lleva límite de tiempo y de montón: `DOTNET_GCHeapHardLimit=0x20000000 timeout 60 ...`.
- Node se ejecuta como `timeout 20 node --max-old-space-size=512`.
- Ningún sondeo usa longitudes ni reservas gigantes; basta con unos 500 000 elementos o menos.
- Un repro cuyo efecto es agotar la memoria no se ejecuta a tamaño real.
- Los sondeos de desbordamiento de pila van en procesos aparte y limitados.
- No se lanzan órdenes que esperen entrada.
- Se compila de una en una y con al menos 1200 MB libres.
- No se cierran procesos del usuario, como `dota2`.
- Al terminar se ejecuta `dotnet build-server shutdown`.
