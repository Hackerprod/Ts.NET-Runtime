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

## Top-level statements

Every top-level statement runs in the module initialiser, in source order:
expression statements, declarations (including `export let a = 1, b = 2;` and
destructuring), and control flow (`if`, `for`, `for-of`, `for-in`, `while`,
`do`, `try`, `switch`, blocks and labelled statements). Variables declared
directly at module level are module globals, visible to functions and to
importers (live binding). Names declared inside a nested top-level statement
(block, loop header, `catch` variable, `case`) are locals of the initialiser:
they may shadow a module global without changing it, and closures capture them.
An importer reads the values its dependency assigned in loops or branches,
because dependencies initialise first.

- `return` at module level is an error (`'return' is not allowed at module top
  level`); `break`/`continue` outside a loop is `TS2016`.
- `var` directly at module top level is a module declaration like `let`; `for (var ...)` headers keep working (for-local). A `var` in any other nested top-level statement (`if`, block, `try`, `for...of`) is a compile error; inside functions it is function-scoped and hoisted. See [`var-and-comma.md`](var-and-comma.md).
- Known limits that predate this and are not specific to modules: a `let` loop
  variable is one binding for all iterations (closures created in the loop see
  the last value), and reassigning a captured closure variable is not seen by
  the earlier closure.
- Source that used to be dropped (a top-level `if` or loop in a sample) now runs.

## Classes with the same name in several modules

Per-module class identity is not implemented yet (ROADMAP RT-30, open as
RT-30b): runtime class names are the plain source names. Building or linking
modules that declare a class of the same name with runtime members (fields,
methods, accessors, constructor or statics), at any nesting depth, fails with
an error naming the class and both files, for example
`Class 'Box' is declared in both 'a.ts' and 'b.ts'; ...`. Empty classes are
accepted. Classes whose identity the linker already carries are exempt: ordinary
`Error` subclasses and classes in the `Uint8Array`, `Math`, tagged-reference and
typed-dot proof tables. Rename one of the classes (or share one module).
