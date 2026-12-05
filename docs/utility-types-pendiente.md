# Tipos utilitarios (RT-79): diseño aparcado

No está implementado, y el diseño que sigue necesita los cambios obligatorios antes de escribirse.

## Cómo funciona hoy

- `Record<K, V>` funciona, salvo `Record<never, V>` y las combinaciones con los utilitarios.
- `Pick`, `Omit`, `Partial`, `Required` y `Readonly` caen en el final de `Binder.ResolveNamedType` y producen una clase opaca sin miembros que ignora sus argumentos.
- Sobre ese tipo opaco se rechazan los literales, la lectura de miembros, el paso de un objeto a un parámetro y `extends`.
- Sobre ese tipo opaco se aceptan sin diagnóstico la aridad incorrecta, las claves inexistentes, `new Partial<U>()` y el paso entre instancias incompatibles del mismo utilitario.

## Diseño propuesto

- Solo cambian el binder y el sistema de tipos, sin tocar parser, IR, VM, host ni formato de bytecode.
- Una rama nueva en `ResolveNamedType`, antes del tipo opaco, expande el utilitario a una interfaz anónima superficial marcada como utilitario.
- Las fuentes admitidas son interfaces, alias de objeto, miembros públicos de instancia de clases, tipos de literal, intersecciones de estas y otros utilitarios.
- `Partial`, `Required` y `Readonly` se distribuyen sobre uniones de objetos y conservan `null`.
- `Readonly<T[]>` es `readonly T[]`, y sobre un primitivo, `any` o un `Record` ancho se devuelve la fuente.
- Opcional se representa como `TsNullableType`, `Partial` envuelve, `Required` desenvuelve, `Readonly` marca `IsReadonly` y `Pick` y `Omit` filtran.
- `Pick` exige claves literales existentes, `Omit` ignora las inexistentes y la aridad incorrecta es error.
- La asignación desde o hacia un utilitario es estricta en un solo sentido, sin cambiar la regla de las interfaces escritas por el usuario.
- Lo no soportado conserva el tipo opaco de hoy, sin diagnóstico nuevo.
- Los parámetros de tipo sin instanciar quedan para una segunda etapa.
- El código vive en un parcial nuevo `Binder.UtilityTypes.cs` y una marca en `TsTypes.cs`.

## Cambios obligatorios sobre el diseño

1. La comparación estructural debe terminar sobre tipos recursivos, con atajo por referencia, pares asumidos a través de arreglos, nullable, uniones, funciones y métodos, tope de profundidad y caché.
2. Dos expansiones del mismo utilitario sobre la misma fuente y claves deben reconocerse como el mismo tipo sin recorrer miembros.
3. El tipo opaco debe marcarse como utilitario sin expandir y ser compatible en ambos sentidos, también en arreglos, nullable y ternario, con otro opaco del mismo nombre, con sus expansiones y con los resultados que pasan tal cual.
4. La detección de parámetros de tipo sin instanciar debe ser profunda (función, `Map`, `Record`, intersección, objeto genérico) y con guarda de visitados.
5. El spread de un utilitario no debe volver nullable un valor ya presente ni copiar `readonly` al literal resultante.
6. La rama utilitaria no debe activarse si el módulo declara en cualquier posición un alias, interfaz, clase o enum con ese nombre.
7. La regla estricta debe aplicarse también a elementos de arreglo, `Promise`, destino nullable o unión y ternario.
8. Los overrides deben comparar utilitarios por compatibilidad mutua y no por nombre, y seguir admitiendo el opaco frente al expandido.
9. La expansión solo se difiere si la fuente está incompleta, se fuerza cuando alguien consulta miembros durante la pre-declaración y nunca deja observable un cascarón vacío.
10. `Readonly<T[]>` debe admitir el índice literal `"length"` y las cadenas numéricas canónicas.
11. Una fuente cuyos miembros seleccionados sean accesores debe quedar opaca en los cinco utilitarios, salvo que se compruebe que la lectura por interfaz los ejecuta.

## Límites del diseño

- Sobre un parámetro de tipo sin instanciar el resultado no tiene miembros.
- `Pick` y `Omit` no admiten uniones.
- No se admiten fuentes con firma de índice, colecciones ni tuplas.
- `Partial` admite también `null`.
- `Readonly` solo impide la escritura por punto (RT-92).
- `{ ...base, ...patch }` con una interfaz esperada necesita `as T` mientras RT-88 siga abierto.
- Un `for...of` sobre `Readonly<number[]>` alimentado desde `any` cambia al recorrido de arreglo tipado y su bytecode difiere.

## Compatibilidad

- Los programas de producción del GC deben compilar a imágenes de módulo idénticas byte a byte.
- Cada rotura que el diseño original causaba (recursión sin fin, APIs genéricas opacas, spread, declaraciones de usuario homónimas, tipos condicionales y `keyof` adelantados) necesita una prueba que conserve el comportamiento actual.
