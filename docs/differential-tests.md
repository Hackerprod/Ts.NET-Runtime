# Pruebas diferenciales de tipos contra tsc y node

Una prueba diferencial hace la misma pregunta de tipado sobre muchas combinaciones de tipos y compara el motor con dos oráculos: `tsc 5.9.3 --strict` (¿acepta el programa?) y `node` (¿qué imprime?). Cada discrepancia tiene que estar explicada por una clase de `known-limits.tsv` que cite un ticket RT abierto de [`ROADMAP.md`](../ROADMAP.md). Las pruebas de xUnit no necesitan node, tsc ni red: leen los ficheros de la fixture y ejecutan solo el motor.

Fixtures actuales (`tests/TypeSharp.Tests/Fixtures/<Nombre>/`): `ConditionalJoin` (RT-135a, tipo de `c ? a : b`), `NullishJoin` (RT-135b, tipo de `a ?? b`) e `IsArrayNarrow` (RT-144, tipo de `x` en las dos ramas de `Array.isArray(x)`; ver la sección siguiente). El arnés es común (RT-135c1); la biblioteca de generación y la matriz nueva son RT-135c2.

## `IsArrayNarrow` (RT-144)

Programas con `Array.isArray(x)` y un consumidor de `x` en cada rama; `generate.js` es determinista (sin azar) y lo regenera byte a byte (dos ejecuciones, mismo SHA-256 de `cases.jsonl`). Familias por el primer segmento del id: `g` (matriz de 27 tipos izquierdos por 9 formas de guarda: `c ? a : b`, `if/else`, salida anticipada, `!`, `&&`, `||`, `switch (true)`, `=== true`, cierre), `p` (rutas `o.v` y `this.v`), `h` (flujo, cierres, sombreado, alias, genéricos, tipos parecidos a arreglos), `c` (estrechamientos encadenados y asignaciones), `r77` y `r77i` (aritmética sobre elementos `any`), `s` (las formas de `battlerite`), `fo` (`for...of` sobre `any[]`) y `x` (curados: los repros de las filas RT-144, RT-160, RT-161, RT-162, RT-77 y RT-75). La semilla son los 618 programas de la validación independiente de RT-144; salen del generador 21 de ellos porque fallan por algo ajeno a la guarda (sintaxis o globales que el motor no tiene, un literal de arreglo contra un parámetro unión, alias de tipo recursivos, `entries()`, narrowing en cierres tras la última asignación, `instanceof Array`, una `async main` que el arnés no espera), con su motivo en `UNRELATED` de `generate.js`; los tipos izquierdos `E | number[]` (un miembro de `enum` no se puede usar como valor de su tipo) y los argumentos `new Set([1])`, `new Map([...])` y `[new Foo()]` contra un parámetro unión se sustituyeron por ayudas del preludio (`aSet()`, `aMap()`, `foos()`). Las etiquetas de `tsc` de esta fixture son hechos del programa (`argNoArray`, `argAny`, `argUnknown`, `argReadonlyTuple`, `isArrayCompared`, `isArraySwitchCase`, `isArrayElementAccess`, `isArrayOptionalChain`, `isArrayAlias`, `anyOperand`, `anyArrayToTyped`, `forOfBodyPush`, `classArrayShadow`...). Las clases `SILENT` citan RT-77 (elementos `any`: `x | 0`, `* 4294967296`, `<< 1`, `== 1`, y un `any[]` sin comprobar contra `number[]`), RT-75 (`for...of` recorre una instantánea) y RT-162 (`class Array`); las `LOUD`, RT-160, RT-161 y RT-75 (cadena literal y tupla).

## Ficheros de una fixture

| Fichero | Quién lo escribe | Contenido |
| --- | --- | --- |
| `cases.jsonl` | `generate.js` (node + tsc) | Una línea de cabecera (`typescript`, `node`, `prelude`) y un programa por línea: `id`, `body`, `tsc` (vacío si tsc lo acepta), `node` (salida), `tags` opcionales |
| `known-limits.tsv` | a mano | Una clase por fila: `class`, `kind`, `rt`, `reason`, regex de `id`, de `detail`, de `tags` y `flags` (las tres últimas opcionales) |
| `fixture.json` | a mano; `RT_DIFF_UPDATE=1` rescribe los campos de recuento y resumen | Manifiesto: oráculo fijado, regla de grupos, número exacto de programas, SHA-256, mínimo por grupo, repros obligatorios, curados conocidos, clases sin RT con su techo |
| `claims.tsv` | el arnés (`RT_DIFF_UPDATE=1`) | Libro de reclamaciones: una fila por discrepancia con todas las clases que coinciden |

`cases.jsonl`, `known-limits.tsv`, `claims.tsv` y `fixture.json` están fijados a `eol=lf` en `.gitattributes`; el SHA-256 se calcula sobre el texto con saltos LF, así que un `core.autocrlf=true` no lo rompe.

## Tipos de discrepancia

* `SILENT`: tsc acepta, el motor compila y ejecuta, y la salida difiere de node. Necesita un RT abierto.
* `LOUD`: tsc acepta y el motor da un error de compilación. Necesita un RT abierto (o figurar en `untracked` de `fixture.json`, ver más abajo).
* `LENIENT`: tsc rechaza y el motor acepta. Necesita un RT abierto, o la marca `by-design` documentada en este fichero.
* `TIMEOUT`: el motor no terminó un programa en `RT_DIFF_TIMEOUT_S` segundos. Ninguna clase puede reclamarlo: es un fallo con el id.

Una discrepancia la reclama la primera fila de `known-limits.tsv` cuyo `kind`, `id`, `detail` y `tags` coinciden (mismas opciones de regex que las pruebas originales: `CultureInvariant`, y `Singleline` para `detail`). Las etiquetas (`tags`) se comparan con el texto `" etiqueta1 etiqueta2 "`. Una clase reclama por las etiquetas calculadas por tsc cuando trata de una propiedad del tipo, y por la regex del `id` solo en las filas curadas `x.*`.

## Reglas que comprueba `Fixture_LimitsData` (sin motor)

1. Toda clase `SILENT` cita `RT-n` y esa fila existe como FILA ABIERTA de `ROADMAP.md` (`| RT-n |` al inicio de línea; una fila cerrada `| nn | RT-n |` no vale: un ticket cerrado no mantiene viva una clase). Lo mismo para cualquier RT citado.
2. Una clase `LOUD` sin RT, o una `LENIENT` sin RT que no sea `by-design`, tiene que figurar en `untracked` de `fixture.json` con un techo de discrepancias que reclama en primer lugar. El techo cuenta discrepancias, no clases: una clase no puede crecer ensanchando una regex. Hoy `untracked` está vacío en las tres fixtures.
3. `by-design` solo existe en clases `LENIENT` y exige que el nombre de la clase aparezca entre comillas invertidas SOLO dentro de la sección "Límites por diseño" (hasta el siguiente encabezado) de este fichero.
4. El mismo nombre de clase lleva el mismo RT (y la misma marca `by-design`) en todas las fixtures (`CrossFixture_SameClassSameRt`).
5. Nombres de clase únicos, `kind` y `flags` conocidos, regex que compilan, cada clase coincide con algún programa y cada etiqueta que menciona su regex de etiquetas existe en algún programa (solo se comprueban las etiquetas dentro de alternancias entre paréntesis `(a|b)` y de lookaheads `(?=.* tag )`; una etiqueta suelta fuera de ellas no se verifica).
6. El RT citado no se comprueba por relevancia, solo por existencia: el informe (`RT_DIFF_REPORT`) y `claims.tsv` muestran el RT de cada clase con su prioridad para que lo revise una persona.

## Reglas que comprueba `Fixture_CasesData` (sin motor)

Número exacto de programas y SHA-256 (con LF) de `cases.jsonl` contra `fixture.json`: borrar una fila que concuerda con el oráculo (el 65 % de las filas) no cambia ningún resultado, así que solo esta comprobación lo ve. Ids únicos con caracteres `[A-Za-z0-9._-]`; repros obligatorios (`requiredCurated`) presentes; `knownCurated` existe; los grupos particionan los programas (cada programa en un solo grupo, tamaños que suman el total, mínimo por grupo); recuento de cuerpos duplicados (ver abajo); `typescript` y la versión mayor de node de la cabecera igualan al `oracle` del manifiesto.

Cuerpos duplicados: el generador emite algunos cuerpos con ids y etiquetas de eje distintos (`duplicateBodyGroups`: 45 en `NullishJoin`, 1 en `ConditionalJoin`), así que una discrepancia de uno de ellos cuenta dos veces en las cifras (64 de las 908 de `NullishJoin`). No se cambian los datos (los `cases.jsonl` registrados son byte a byte los de RT-135a/b); el recuento es un tope que no puede crecer, el informe muestra las discrepancias sobre cuerpos distintos y la identidad de un programa para deduplicar o cachear es su cuerpo MÁS sus etiquetas de eje (`exactDuplicateGroups`: 0 en `NullishJoin`; `ConditionalJoin` no tiene etiquetas, así que su único duplicado cuenta como exacto y el 1 es un tope que no puede crecer). Una caché que use solo el cuerpo reasigna etiquetas.

## Pruebas de xUnit

Todas se descubren desde `fixture.json`; ninguna llama a node.

| Prueba | Qué hace |
| --- | --- |
| `Fixture_CasesData`, `Fixture_LimitsData`, `CrossFixture_SameClassSameRt` | Datos, sin motor (milisegundos) |
| `Group(fixture, group)` | Ejecuta solo los programas de un grupo (hoy 34 en `ConditionalJoin`, por el primer segmento del id, 36 en `NullishJoin`, por la etiqueta `l:` del tipo izquierdo más el grupo `x` de los curados, y 9 en `IsArrayNarrow`, por el primer segmento del id) y falla con solo sus líneas `unlisted ...` |
| `Fixture_NoStaleClass(fixture)` | Una clase sin ninguna coincidencia es `stale`; una que coincide pero nunca es la primera es `shadowed`; los techos de `untracked` |
| `Fixture_Ledger(fixture)` | Compara `claims.tsv` con el resultado real y agrupa la diferencia |
| `DifferentialTamperTests` | Manipulaciones en memoria (ver abajo) |
| `Sweep_ExternalCases` | Con `RT_DIFF_CASES=<cases.jsonl>` ejecuta un barrido fuera de la fixture contra los límites de `RT_DIFF_FIXTURE`; sin la variable escribe `SKIPPED` y termina (xunit 2.9.3 no tiene `Theory(SkipTestWithoutData)` ni `Assert.Skip`) |

Los resultados del motor se memorizan por programa: los grupos y las pruebas de toda la fixture no ejecutan nunca el motor dos veces sobre un programa. Un único semáforo estático (`RT_DIFF_JOBS`) limita los motores simultáneos de todas las fixtures; cada programa tiene un tiempo máximo.

Variables de entorno:

| Variable | Efecto |
| --- | --- |
| `RT_DIFF_JOBS` | Motores a la vez (por omisión `min(4, núcleos)`; usar 2 en un portátil de 8 GB cargado y en los barridos) |
| `RT_DIFF_TIMEOUT_S` | Tiempo máximo por programa (30); al vencer, el programa se da por fallido y la tarea del motor se ABANDONA, no se cancela: sigue consumiendo CPU y memoria mientras entran motores nuevos, así que en el portátil de 8 GB varios cuelgues seguidos se acumulan (usar `RT_DIFF_JOBS=2` y cortar la ejecución si aparece más de un `TIMEOUT`) |
| `RT_DIFF_DUMP=<dir>` | Escribe `<fixture>.dump.tsv` con cada discrepancia (`id`, `kind`, detalle, etiquetas) |
| `RT_DIFF_REPORT=<dir>` | Escribe `<fixture>.report.md`: cifras para pegar en el mensaje del commit (discrepancias por clase, RT con prioridad, reclamadas varias veces, explicadas solo por clases `catchall`, cuerpos duplicados) |
| `RT_DIFF_UPDATE=1` | Rescribe `claims.tsv` y los campos de recuento de `fixture.json` en el árbol de fuentes (se niega si existe `CI`) |
| `RT_DIFF_CASES`, `RT_DIFF_FIXTURE` | Barrido externo (ver arriba) |

Comandos (desde la raíz del repositorio; `DOTNET_ROLL_FORWARD=Major` si solo hay runtimes más nuevos que net9.0):

```
dotnet test tests/TypeSharp.Tests -c Release --filter "FullyQualifiedName~Differential"
dotnet test tests/TypeSharp.Tests -c Release --filter "DisplayName~Fixture_LimitsData|DisplayName~Tamper"   # sin motor
dotnet test tests/TypeSharp.Tests -c Release --filter "DisplayName~Group" # una fixture: DisplayName~NullishJoin
RT_DIFF_UPDATE=1 dotnet test tests/TypeSharp.Tests -c Release --filter "DisplayName~Fixture_Ledger"
```

Presupuesto en el portátil de 4 hilos y 8 GB: las pruebas sin motor tardan menos de 2 s; `--filter Differential` unos 20 s y menos de 400 MB; no poner tiempos en ninguna prueba.

## El libro de reclamaciones (`claims.tsv`)

Una fila por discrepancia: `id`, `kind`, clases que coinciden (ordenadas por nombre, la primera que reclama marcada con `*`), RT de la primera y, solo en `SILENT`, un hash de 6 hex de la salida del motor con los nombres de tipo .NET (`TypeSharp.…`) normalizados a `<net-type>` (un cambio de nombre de espacio de nombres no es un cambio de tipado; las salidas `LOUD` contienen rutas temporales y no se hashean).

El problema que resuelve: "gana la primera fila" ocultaba un arreglo parcial, porque al corregirse el RT de la primera clase sus casos caían en una clase más amplia (`member-on-union`) y la prueba seguía en verde. La prueba del libro falla con cualquier diferencia y la agrupa en `newly disagreeing`, `now agreeing (fixed or row removed)`, `moved to another first class`, `secondary class set changed`, `RT of the first class changed` y `SILENT output changed`.

Quién lo actualiza y cómo se revisa: quien cambia el motor, una clase, una regex o la fixture ejecuta `RT_DIFF_UPDATE=1` y el diff de `claims.tsv` forma parte del commit; el revisor lo lee por cubos. Un arreglo debe aparecer como `now agreeing` o `moved`, nunca como un cambio inexplicado. Añadir una clase que solapa filas existentes reescribe el conjunto secundario de esas filas: es ruido esperado. `RT_DIFF_UPDATE` no es una puerta: lo que protege es la revisión del diff.

## Añadir un eje a una fixture existente (con los `generate.js` actuales)

La biblioteca común es RT-135c2; hasta entonces cada fixture tiene su `generate.js`.

1. Necesitas node y TypeScript 5.9.3 exacto (`TSDIR` apunta a su carpeta). No hay red en las pruebas; para generar, `npm ci` o una copia local ya instalada.
2. Edita el generador: añade el tipo izquierdo, el operando derecho, la forma o el consumidor. La estabilidad depende de la fixture. `NullishJoin`: solo añadir un tipo izquierdo AL FINAL de `LEFTS` conserva las filas (el diff solo añade; medido +67 filas y 0 quitadas); insertar en medio o al inicio reselecciona cerca del 43 % de los programas. `ConditionalJoin`: ningún eje es estable (el contador global `k` recorre K x K y `P[k % P.length]`): cualquier cambio de K, P o C reselecciona cerca del 92 % de los programas (medido: al añadir un valor al final de K cambian de id 1265 de 1368 filas y se añaden 1366). Con `ConditionalJoin` espera un diff enorme de `cases.jsonl` y de `claims.tsv`, discrepancias nuevas y clases nuevas, y revísalo como un cambio de selección, no como una adición.
3. `node generate.js` (96 s y 241 s en una máquina descargada; 4 a 14 minutos según la carga: medido 203 s y 629 s con la máquina ocupada). Cuenta por id cuántas filas se conservan antes de seguir; en `NullishJoin` con un valor añadido al final, el diff de `cases.jsonl` solo debe AÑADIR filas y las ya registradas no deben cambiar de cuerpo, `tsc` ni `node`.
4. Cuerpos duplicados: no añadas variantes que generen el mismo cuerpo bajo etiquetas de eje distintas (ver arriba).
5. `RT_DIFF_UPDATE=1` sobre `Fixture_Ledger` para ver el estado nuevo (actualiza recuento, SHA-256, mínimos de grupo y libro). Ejecuta `Group` y `Fixture_NoStaleClass`.
6. Para cada discrepancia sin explicar: clasifícala (ver abajo), escribe o amplía una clase en `known-limits.tsv`, abre una fila RT en `ROADMAP.md` si es `SILENT` o `LOUD`, y repite `RT_DIFF_UPDATE=1`.
7. Pega `RT_DIFF_REPORT` en el mensaje del commit.

## Añadir una fixture nueva

1. `Fixtures/<Nombre>/cases.jsonl` con la cabecera y las líneas (mismo formato; las etiquetas son hechos de tsc, nunca del motor).
2. `fixture.json`: `groupBy` (`tagPrefix` para etiquetas `l:`, o `idRegex` con un grupo, más `curated` para los ids `x.`), `oracle` (`typescript`, `nodeMajor`), `requiredCurated` y `knownCurated`; los recuentos y el SHA-256 los rellena `RT_DIFF_UPDATE=1`.
3. `known-limits.tsv` vacío salvo la cabecera; ejecutar con `RT_DIFF_DUMP` y escribir las clases.
4. Las entradas del `csproj` ya copian `Fixtures/*/fixture.json` y `Fixtures/*/claims.tsv`; `cases.jsonl` y `known-limits.tsv` se añaden a mano con su `None Update`.
5. Añadir en `.gitattributes` las dos líneas de `cases.jsonl` y `known-limits.tsv` de la fixture (`claims.tsv` y `fixture.json` ya los cubren comodines).

## Escribir una clase

* La razón dice qué está mal en el motor, no qué hace la prueba.
* Reclama por etiquetas de tsc; la regex del `id` solo para filas curadas; la de `detail` solo para separar mensajes del motor. Una clase que usa `.` en todo es un comodín: márcala `catchall` (el informe cuenta las discrepancias que solo explica un comodín).
* Las clases se ordenan de la más específica a la más amplia: la primera coincidencia reclama.
* Al corregir un ticket: ejecuta `Group`; las filas que dejan de discrepar salen en `now agreeing`; borra la clase si queda vacía, cierra la fila RT (y todas sus clases en el mismo commit), `RT_DIFF_UPDATE=1`.

## Versiones del oráculo

* TypeScript 5.9.3 exacto (`fixture.json` `oracle.typescript` y la cabecera de `cases.jsonl`); no vale `^5.x`. La plantilla `templates/standard-ts/package.json` usa `^5.7.3` por ser un producto distinto y no se toca aquí.
* node: se fija la versión mayor (`oracle.nodeMajor`, hoy 26; la cabecera guarda la completa). Las salidas dependen de `String(function)` y de textos de error, no de parches.
* Cambiar una versión del oráculo es un commit propio: regenera cada fixture y revisa el diff de `cases.jsonl` como cambio de oráculo, nunca junto a un cambio del motor.
* Ninguna prueba usa la red ni node. Solo los generadores necesitan node y TypeScript.

## Pruebas de manipulación

`DifferentialTamperTests` aplica una manipulación a datos sintéticos y a los ficheros reales, sin motor, y afirma el fallo concreto: salida de node alterada en una fila que concuerda (la absorbe una clase `SILENT` ancha; solo el libro la ve), tsc invertido en los dos sentidos (lo absorbe una clase `LOUD`; el libro ve `newly disagreeing` o `now agreeing`), fila que concuerda borrada (recuento y SHA-256), RT cambiado a otro RT abierto (cubo `RT of the first class changed`), `RT-9999`, fila de ROADMAP borrada o cerrada, regex ensanchada, primera clase eliminada, `kind` cambiado, techo de `untracked` superado, clase duplicada, regex que no compila, etiqueta inexistente, clase `stale` y `shadowed`, programa sin grupo, cuerpo duplicado, oráculo distinto, mismo nombre con distinto RT.

## Límites por diseño

El motor no es un verificador completo de tipos: acepta programas que `tsc --strict` rechaza. En esos programas node lanza o da `undefined`, así que no hay una semántica que conservar y el hueco no es una regresión de tipado; las clases siguientes quedan como `by-design` y siguen reclamando sus discrepancias en el libro:

* `lenient-forof`: `for...of` sobre un valor que no es iterable.
* `lenient-index`: `w[0]` sobre una unión o un tipo sin índice.
* `lenient-call`: llamar a un valor estrechado a `never` o a un no función.
* `lenient-in`: `"p" in w` con un miembro primitivo en la unión.
* `lenient-typeof`: una guarda `typeof` que nunca se cumple.
* `lenient-instanceof`: `w instanceof K` con un miembro primitivo o función en la unión.
* `lenient-union-arithmetic`: aritmética que tsc rechaza sobre uniones.
* `lenient-spread-overwritten`: propiedad sobrescrita por un spread posterior (TS2783).
* `lenient-member`: miembro o índice inexistente en la unión (TS2339, TS7053); además `catchall`.
* `lenient-any-isarray`: `Array.isArray(x)` con `x: any` no estrecha (tsc da `any[]` y rechaza `x.name`, TS2339); estrechar `any` cambiaría además la clase `.length` de RT-138 y las imágenes de `GC/570`.
* `lenient-type-error`: errores de tipo de tsc (TS2322, TS2349, TS2362, TS2365, TS2367, TS2454, TS2678) que el motor no comprueba sobre la unión; además `catchall`.

Dos casos que la guarda `Array.isArray` dejó de tapar con un error de compilación (RT-144) caen aquí por diseño, sin valor erróneo: comparar `v.length === 0` sobre una tupla de longitud fija (TS2367) y usar una `var` asignada solo en una rama (TS2454); el motor los acepta como a cualquier programa que `tsc --strict` rechaza.

Los huecos que sí son defectos tienen fila RT: RT-160 (`lenient-readonly-tuple`: la rama falsa de `readonly [number, string] | string`), RT-158 (nulabilidad y `unknown`: `lenient-possibly-undefined`, `lenient-unknown-use`, `lenient-unreachable-nullish`) y RT-159 (`unannotated-return`, `lenient-implicit-any`). Las clases `LOUD` sin fila de antes de RT-135c1 pasan a RT-153 (`instanceof-intersection`), RT-154 (`forof-union`), RT-155 (`union-arithmetic`), RT-156 (`array-literal-element`) y RT-157 (`unknown-member`); `typeof-dead-guard` y `member-on-union` de `ConditionalJoin` citan RT-148 y RT-145 como en `NullishJoin`.

## Lo que el arnés no hace

* No escribe clases solo: una clase necesita una razón y un RT escritos por una persona.
* No ejecuta barridos de decenas de miles de programas por omisión (`Sweep_ExternalCases` es opt-in, por tandas de 500 y con `RT_DIFF_JOBS` bajo).
* No genera programas ni usa node: eso es `tools/differential` (RT-135c2), con `typescript@5.9.3` exacto y su `package-lock.json`, una caché que guarde solo datos de tsc y una selección sin historia por hash.
* No comprueba que el RT citado describa la clase (solo que existe y está abierto).
