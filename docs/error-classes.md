# Error classes, `instanceof` and narrowing in `catch`

Delivery 2 of RT-12 (RT-12b, RT-12c, RT-12d). RT-12a, the host exception, is in
[`object-functions.md`](object-functions.md).

## Error as a class type (RT-12b)

`Error`, `TypeError`, `RangeError`, `SyntaxError`, `URIError`, `EvalError` and
`ReferenceError` are builtin class types. `Error` has `message: string`,
`name: string`, `stack: string` and `cause: any`; the others derive from it.
The constructor takes `(message?, options?)`; `options.cause` is kept.

```ts
// errors.ts
export class Failure extends Error {
    constructor(public code: number, msg: string) { super(msg); }
}
export class NotFound extends Failure {}          // implicit constructor forwards (code, msg)
```

Such classes may be exported, have parameter properties, field initialisers,
methods, getters and statics, form hierarchies across modules, and live in a
module that also exports async functions. `Object.setPrototypeOf(this, X.prototype)`
inside a constructor is accepted and does nothing. A class with no constructor
whose base chain reaches `Error` gets the TypeScript implicit constructor that
forwards the base parameters. Known gaps that are not specific to errors:
`super.method()` is not supported, a plain (non-error) derived class without a
constructor still does not run its base constructor, and a call through a
base-typed reference is bound statically.

The narrow GC-15 shape (`class N extends Error { constructor() { super("x") } }`,
nothing exported but primitive functions) keeps its private-key lane and its exact
bytecode. A unit the lane declines, or accepts but then fails to type, is bound
again as ordinary classes, so no existing accepted program changes. The lane
diagnostics are still produced when `TypeScriptCompilation.RetryDeclinedErrorSubclasses`
is false (the tests of the lane use that).

### Members

| Read | Result |
| --- | --- |
| `e.name` | own `name` if a script assigned one (`this.name = "X"`, enumerable like Node), else the nearest builtin ancestor: `"Error"` for `Failure`/`NotFound`, `"RangeError"` for `class B extends RangeError`. Never the user class name. Works on `any` receivers. |
| `e.message` | own message; `super()` or `super(undefined)` gives `""`; `super(42)` gives `"42"` |
| `e.stack` | string `"Name: message"` (`"Name"` for an empty message), computed on read, never stored, no frames |
| `e.cause` | `options.cause` when given, else `undefined` |
| `String(e)`, `` `${e}` `` | `"Name: message"` |
| `JSON.stringify(e)` | own enumerable fields only: `{}` for a plain Error, `{"code":1}` for `Failure` |

`message` and `cause` are own but non-enumerable: `Object.keys/values/entries/assign`,
spread, `for...in` and `JSON.stringify` skip them through the single rule
`NativeObjectKeys.IsHiddenKey`. A subclass field literally named `message` is
hidden too. Errors raised by the VM itself (`RangeError`, `SyntaxError`, ...) still
carry an own `name` field, so `Object.keys(vmError)` lists `name`.

`catch (e)` is `any`: `e.code` compiles for every thrown value (a thrown string
reads `undefined`). `catch (e: unknown)` still needs narrowing.

## `instanceof` by lineage (RT-12c)

`x instanceof C` compiles to `InstanceOfClass <class link name>` and asks whether the
class name of `x` is `C` or derives from it. Right operands: a class declared in the
module, imported (also under an alias, or re-exported), a `const` holding one, or an
unshadowed `Error`, `TypeError`, `RangeError`, `SyntaxError`, `URIError`. The left
operand can be anything: primitives, `null`, `undefined`, arrays and functions give
`false`. `instanceof Array/Map/Set/Date/Object/...`, `let` aliases, functions and
expressions are compile errors. Not covered: `Symbol.hasInstance`, `new.target`,
`constructor.name`, `AggregateError`, `Error.captureStackTrace`.

The class names are the link names that `TsObject.TypeName` carries, so aliased imports
and generic classes (`Box<T>` is `Box`) work. Each module that needs it carries a
lineage table (class name to base name), a new bytecode section:

* Version 20, written only when a compilation uses `instanceof`, or declares a class that
  derives from the builtin Error family (then every module that declares classes carries
  its table). Any other image keeps the version it had, including GC-14 and GC-15 modules,
  which stay byte-identical. Images from earlier runtimes load unchanged; an older runtime
  rejects a version 20 image by its version.
* The verifier checks the string operand, that rows are acyclic and bounded, and that an
  image using the instruction declares version 20.
* The linker unions the tables of the generation on every link, so a hot reload that
  changes a base class replaces the old rows. Two modules giving the same class name two
  different bases is a link error.
* `DuplicateClassValidator` also rejects same-named classes with no members when the name
  is an `instanceof` target. Anonymous class expressions are not in the table.
* VM-raised errors and GC-15 classes are in the Error family without a table row.

The GC-14 declared-class lane is tried first and keeps what it accepts; everything else
uses the lineage test. `ErrorLaneDifferentialTests` compiles lane programs through both
paths and checks the answers agree.

## Narrowing (RT-12d)

`if (x instanceof C)` narrows `x` (a local, a parameter, or a `this.a.b` path) to `C` in the
true branch, using the RT-10 machinery: `!`, `&&`, early exit, `else`, assignment kills,
closure barrier. For `any`/`unknown` the false branch keeps its type; for a union the false
branch drops the members that are `C` or derive from it.

## Host

`TypeSharpScriptException` (RT-12a) reports `ScriptClassName` as the class (`"Failure"`,
`"NotFound"`, `"RangeError"`), `Name` through the fallback (`"Error"`), `ScriptMessage`,
and `Fields` including `code`. Both `Invoke` and `InvokeAsync` produce it; `Message` is
unchanged. `Fields` still contains `message` (and `cause`).

## Limites conocidos (revision D2)

- `e.toString()` no existe en `Error` (con tipo estatico: "No member toString"; via `any` falla en ejecucion). Usar `String(e)` o `${e}`. Seguimiento: RT-54.
- El estrechamiento por `instanceof` no actua sobre clases genericas como objetivo (`A | G<number>`): `Binder.Narrowing.cs` las omite a proposito. Seguimiento: RT-54.
- Dos clases vacias del mismo nombre con bases distintas (`extends Error` frente a ninguna) no se detectan al construir; fallan en la primera invocacion con `BytecodeVerificationException`. Seguimiento: RT-54.
- `new.target` da el error de parser "Expected identifier, got Dot" en lugar de un diagnostico dedicado.
