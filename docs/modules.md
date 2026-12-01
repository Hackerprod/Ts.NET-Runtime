# Multi-module programs

Modules are `.ts` files that import each other with relative specifiers
(`./x`, `../y`, extension optional). All modules of a runtime are linked into
one image. Name the entry file something other than a lone `main.ts` (a single
`main.ts` is named after its parent directory).

## Initialisation order

Top-level code of each module (module globals such as `export const A = f()`,
class static blocks, top-level calls like `app.post("/p", handler)`) runs once
per runtime generation, in dependency order: every module is initialised after
all the modules it imports (a topological order of the import graph). The order
no longer depends on file names or on the order the files were added.

- The order comes from `TypeScriptCompilation.ModuleOrder`, is stored on
  `RuntimeGeneration.ModuleInitOrder` and is written into the linked image
  (`BytecodeModule.ModuleInitOrder`), which `TypeSharpRuntime` and the
  interpreter fallback both use. Initialisers not listed there run last, in
  ordinal order.
- Hot reload recompiles every module, so the new generation gets a fresh order.
- Import cycles are rejected at compile time with `TS3003`; there are no live
  cycles to order.
- `ImportAsync` loads a lone module outside the generation; it cannot link to
  other modules and takes no part in this ordering.

## Functions across modules

A call or function value (`app.post("/p", handler)`, `items.map(handler)`) that
refers to an imported function is resolved by the linker to the function of the
module that declares it, so several modules may declare the same function name
(for example `handle`), including through `import { x as y }`, barrels
(`export { x } from`, `export *`) and default or namespace imports. A private
function with the same name as an export does not shadow it.

## Default and namespace imports

- `export default name;` (an identifier, including a function, const or other
  module value) is the same as `export { name as default }`. Other
  `export default <expression>` forms are not supported.
- `import * as m from "./x"` binds a namespace. `m.f(1)`, `m.f` as a value and
  `m.value` resolve statically to the exported symbol. Not covered: using `m`
  itself as a value (`const all = m`, passing it, spreading it) is a compile
  error; `new m.Class()` does not parse; exported enum members are unsupported
  as for named imports; assigning `m.x = ...` is a compile error.
- `import "./x"` (side effects only) is not supported.
