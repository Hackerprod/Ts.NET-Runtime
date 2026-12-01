# Roadmap de compatibilidad de Ts.NET Runtime

Prioridad: cerrar los pendientes que detectó el validador del Game Coordinator (GC), un punto por ciclo. El estado del motor publicado y el de la integración del GC se verifican por separado. Este documento no promete compatibilidad completa con JavaScript o TypeScript.

## Orden de trabajo

| Orden | ID | Pendiente | Prueba de cierre |
| --- | --- | --- | --- |
| 1 | GC-01 | **Cerrado:** `+` con operandos `any` | Dos cadenas se concatenan, número + cadena concatena en ambos órdenes y dos números se suman. Verificar orden de evaluación y conservar los casos correctamente tipados. |
| 2 | GC-02 | **Cerrado:** `String.replace` y `String.split` con regex | Reproducir el fallo silencioso, comprobar `replace(/x/g, "Y")` y `split(/[,;]/)` contra Node y preservar las variantes con cadenas. |
| 3 | GC-03 | **Cerrado:** Excepciones .NET recuperables marcadas explícitamente por funciones del host | Probar una función realmente registrada que lanza en .NET. Definir la frontera capturable en el script sin ocultar cancelaciones, cuotas ni detalles internos del host. Mantener captura de excepciones del propio script. |
| 4 | GC-04 | **Cerrado:** un solo `number` y un solo `bigint` en la frontera con el host | `long`, `int`, `float`, `double` y `decimal` del host son `number` y se comparan por valor con `===`, `==`, `switch`, `indexOf`, `includes` y `Map`/`Set`; `ulong` y `BigInteger` son `bigint` y nunca son iguales a un `number` con `===` (sí con `==`). Los operadores `- * / %`, la comparación y `++`/`--` sobre `any` siguen la aritmética de JS (`3/2` es 1,5; `x/0` es `Infinity`); `ulong` ya no se desborda. `Number.is*` y `typeof` tratan `long` como número; `JSON.parse` conserva los enteros mayores que 2^53 como `long` exacto. Un valor `any`, `int32` o `int64` que entra en un `bigint` declarado se convierte. Bytecode v19 solo cuando se usan las dos instrucciones nuevas. Un `long` ya no se declara `bigint` en el script. Ver [`number-bigint.md`](docs/number-bigint.md) y [`json-parse.md`](docs/json-parse.md). |
| 5 | GC-05 | **Cerrado:** Arrays de tuplas fijas inicializados con pares | `const x: [string, string][] = [["a", "b"], ["c", "d"]]` compila y permite indexar los pares. Los tipos de tupla con un array vacío ya se reconocen. |
| 6 | GC-06 | **Cerrado:** Parámetros opcionales con tipo explícito en flechas | `(x?: number) => x ?? 5` admite llamadas con y sin argumento y conserva las reglas de tipos de las flechas. |
| 7 | GC-07 | **Cerrado:** `JSON.parse` para texto JSON ordinario | Parsear objetos, arrays y valores simples; distinguir JSON inválido y preservar `JSON.stringify`. |
| 8 | GC-08 | **Cerrado:** `Object.keys` para valores ordinarios admitidos | Enumerar las claves propias enumerables de los casos admitidos, con orden comprobado contra Node; no confundir con propiedades heredadas. |
| 9 | GC-09 | **Cerrado:** `TextEncoder.encode` para cadenas ordinarias | Producir `Uint8Array` con los bytes UTF-8 esperados para casos ASCII y no ASCII. |
| 10 | GC-10 | **Cerrado en este alcance:** `RegExp.exec` para literales ordinarios | Coincidencias, capturas posicionales (incluidas las opcionales), `null` sin coincidencia y cursor con `g`/`y`; `.test` preservado. Siguen pendientes las capturas con nombre, el constructor global, `compile`, `toString` nativo, hooks de símbolo y los flags `d` y `v`. |
| 11 | GC-11 | **Cerrado en este alcance:** siete setters locales de `Date` | `setDate`, `setMonth`, `setFullYear`, `setHours`, `setMinutes`, `setSeconds` y `setMilliseconds` dentro del rango representable; pruebas en UTC y Nueva York con cambios de hora. Se preservan lectores y setters UTC; constructores y formatos quedan fuera. |
| 12 | GC-12 | **Cerrado en este alcance:** lectura directa de miembros de `enum` numéricos simples | Una declaración simple anterior permite leer `Enum.Miembro` con valores implícitos y reinicios decimales admitidos. No crea objetos `enum` en tiempo de ejecución. Consultar [los límites](docs/numeric-enum-members.md). |
| 13 | GC-13 | **Cerrado en este alcance:** `Record<string, number>` | Asignaciones completas validadas y lectura tipada por punto o clave literal; los valores incompatibles se rechazan. No admite mutar campos ni generaliza a otros `Record<K, V>`. |
| 14 | GC-14 | **Cerrado en este alcance:** `instanceof` para clases locales simples | Comprueba identidad real: `true` para la clase propia y `false` para otra de igual forma. Se admiten construcciones directas y constantes locales con inicialización comprobada; no herencia ni constructores dinámicos. Solo el bytecode con esta operación requiere v18. |
| 15 | GC-15 | **Cerrado en este alcance:** `class extends Error` | Subclase local simple con constructor explícito y `super("mensaje")` o un parámetro `string`; `.message` tipado y `throw/catch` preservan el mismo objeto. No se exporta la clase ni se cubren subclases indirectas o nuevas capacidades de `Error`. |
| 16 | GC-16 | **Cerrado en este alcance:** `await Promise.resolve(...)` | Llamada directa bajo `await`, con cero o un argumento: primitivos y objetos literales ordinarios sin propiedad propia `then`. Las flechas `async` tipadas conservan su comportamiento. No incluye el constructor, asimilación de thenables ni la API completa de `Promise`. |

## Integración y estado comprobado

- La comparación inicial usó [R27 del motor](https://github.com/Hackerprod/Ts.NET-Runtime/commit/ab02046382a419b6ffdf1ee31cb83102e86dede2) y la revisión `0975bff` fijada por el GC. `i++` sobre un `let` de módulo, inicializadores de campos de clase e `indexOf` con índice inicial ya pasan en el motor publicado y seguían fallando en esa revisión fijada del GC.
- La integración tiene su propia puerta de salida: comprobar la revisión realmente cargada por el GC, probar el validador y confirmar cada caso antes de retirar sus rodeos. Publicar aquí no modifica el repositorio ni la versión del GC.
- Las cuotas son del anfitrión y se expresan en instrucciones de VM, no iteraciones. En la configuración del GC revisada eran 100 millones de instrucciones y la profundidad por defecto de la VM era 256. Es una nota de configuración, no un fallo que cerrar con un cambio al motor.

## Cierre de ciclos

Un explorador identifica y reproduce el punto del ciclo. A prepara el plan, B lo valida, C implementa y D y D′ verifican de forma independiente el candidato exacto. Para un fallo reproducible se guarda un caso rojo en la base y se ejecuta el mismo caso verde tras la corrección, con controles sanos y la batería existente. El orquestador integra solo tras ambos PASS, verifica `main` y anota aquí el identificador y enlace del commit. Una limitación previa o un caso sin reproducir no se presenta como corregido.

| Punto cerrado | Ciclo | Commit verificado |
| --- | --- | --- |
| GC-01 | GC-01 | [`4895c1675`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/4895c1675c17cd6d1540e86ddaabcba6630b2b34) · Strings y Numbers (3.820 pruebas; bytecode anterior verificado) |
| GC-02 | GC-02 | [`9e8b086e`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/9e8b086e9ea47340914a321e27b905c9d677650d) · Expresiones regulares en `String.replace` y `String.split` (3.830 pruebas; bytecode anterior verificado) |
| GC-03 | GC-03 | [`5bf765bd`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/5bf765bdc9fe5272a571ba49654bded68ef0b3e2) · Captura de excepciones recuperables optativas; cancelaciones, límites y otras excepciones sin cambios (3.835 pruebas) |
| GC-05 | GC-05 | [`6e2c045b`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/6e2c045b03eeaa1dc1e1991559a1243c3964228f) · Inicialización contextual de tuplas fijas sin spread interno; posición y longitud comprobadas (3.841 pruebas) |
| GC-06 | GC-06 | [`44981ca5`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/44981ca5d143d5892b273119ada15921920f9b18) · Sintaxis `?:` con tipo anotado en flechas; reglas de llamada preservadas (3.845 pruebas) |
| GC-07 | GC-07 | [`da56a24a`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/da56a24a2c5ba58e553a212aac0ee6c0426bda94) · Objetos, arrays y valores simples; `SyntaxError` en JSON inválido; `JSON.stringify` preservado (3.849 pruebas) |
| GC-08 | GC-08 | [`cdd6cc88`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/cdd6cc88d5de524e5e68bd2646443e61a62581ad) · Claves propias enumerables en el orden validado; límites previos de la VM preservados (3.853 pruebas) |
| GC-09 | GC-09 | [`a5892807`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/a5892807d956f94432cda7daec9c8ceface9a67f) · UTF-8 sin BOM en `Uint8Array` nativo; cadena explícita u omitida (3.861 pruebas) |
| GC-10 | GC-10 | [`42d2430e`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/42d2430e77372dfcb14d6eb44db3dbddb2e658d5) · `exec` con capturas posicionales y cursor compartido con `.test`; capturas con nombre aún no admitidas (3.870 pruebas) |
| GC-11 | GC-11 | [`b04bed0e`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/b04bed0edf9f71f903602c465403d391a0353614) · Siete setters locales de `Date`; desbordes de componentes y cambios de hora comprobados; métodos UTC sin cambios (3.877 pruebas) |
| GC-12 | GC-12 | [`0cf77567`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/0cf77567c9d67a7bbfd35643e44407eecdd32755) · Lectura directa de miembros numéricos simples; sin cambio de formato de bytecode (3.882 pruebas) |
| GC-13 | GC-13 | [`dead9660`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/dead9660ee60f37658a75347c52a873a535790f8) · Instanciación `Record<string, number>` como tipo, con asignación comprobada y lecturas tipadas (3.888 pruebas) |
| GC-14 | GC-14 | [`df2f7f4d`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/df2f7f4d494e3118eaed7f9ea0d14eff6ac4a198) · Identidad de clase en `instanceof`; bytecode anterior preservado y v18 solo para la función nueva (3.894 pruebas) |
| GC-15 | GC-15 | [`dadec9ec`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/dadec9ec09d26632fc10711ba87084aed8dee942) · Error derivado local con mensaje tipado y captura del mismo objeto; lectores anteriores verificados sin añadir formato nuevo (3.901 pruebas) |
| GC-16 | GC-16 | [`f2103d23`](https://github.com/Hackerprod/Ts.NET-Runtime/commit/f2103d235f44a1c603cdc54d73cf2a6236fc00ae) · `Promise.resolve` directo con `await`; el lector anterior abre el bytecode, pero la llamada nueva requiere el motor actualizado (3.908 pruebas) |
