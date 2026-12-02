# Object functions, destructuring headers and host exceptions

Delivery 1 of RT-12 / RT-13. Everything here runs through the same ordered-key
core that `Object.keys` already used.

## Enumeration

`Object.keys`, `Object.values` and `Object.entries` list own enumerable
properties: array indices ascending first, then the rest in insertion order.
Sources:

| Source | Order and notes |
| --- | --- |
| literal / `JSON.parse` result in an image that calls an `Object.*` native | the live ordered-key view (unchanged) |
| class instance, spread/rest result, host object, object of an earlier invocation | insertion order of its field table, integer-like keys first. Only while nothing was ever deleted from it (`delete` marks it); a marked untracked object throws `TypeError` |
| array | present elements only (holes skipped); `entries` gives `["0", v]` |
| string | UTF-16 units |
| number, boolean, bigint | `[]` |
| `null`, `undefined`, no argument | `TypeError: Cannot convert undefined or null to object` |
| `Uint8Array`, `Map`, `Set`, `Date`, boxed strings (Node gives `[]` for Map and Date) | `TypeError: Object.<name> requires a supported ordinary value` |

Methods are not own fields, so a class instance lists only its data fields; a
declared-but-never-assigned field is absent. Runtime-private slots are hidden
by one function (`NativeObjectKeys.IsHiddenKey`) used by keys, values, entries,
assign, spread, rest and `for...in`; the later Error work extends that single
rule.

Typing: `Object.values(r)` is `V[]` and `Object.entries(r)` is `[string, V][]`
for `Record<string, V>` (and `number` for the exact `Record<string, number>`),
`T[]` / `[string, T][]` for `T[]`, `string[]` for a string, otherwise `any[]`
and `[string, any][]`. A `null` or `undefined` literal argument is a compile
error. `const e = Object.entries; e(o)` works but is typed with the loose
default.

Accounting is the `Object.keys` model: the result and the sort scratch are
reserved before work (`RangeError: Object.<name> exceeds supported memory
limits` when they do not fit) and every visited key is debited as an
instruction. A pair array costs 160 + 16 bytes plus its key wrapper.

## assign, hasOwn, hasOwnProperty, fromEntries

* `Object.assign(target, ...sources)` returns `target` itself. `null` and
  `undefined` sources are skipped, array and string sources copy their index
  keys, sources are copied in the order above, later sources win, an
  `undefined` value is stored (the key exists). The target must be a plain
  object or class instance; arrays and primitives give a compile error when
  statically known and a `TypeError` otherwise. Typing: merged anonymous
  literal type for literals, `T & U` for classes and interfaces without
  clashing members, `any` otherwise. Accessors are methods, not own keys, so
  they are not copied.
* `Object.hasOwn(o, k)` and `o.hasOwnProperty(k)` are true for an own key
  including `undefined`-valued ones, array indices and `length`, string
  indices and `length`; inherited names such as `"toString"` are false. The
  method form lowers to the native only when the static type declares no
  member of that name (a class method `hasOwnProperty` wins) and the
  receiver is `any`, a class, an interface or a `Record`. Reached through an
  `any` receiver, a user-defined method of that name is not dispatched.
  Arrays, strings, `Map` and `Set` receivers still report no such member.
* `Object.fromEntries(entries)` takes an array of pairs or a `Map`; later
  duplicates overwrite in place; a non-array element throws
  `TypeError: Iterator value x is not an entry object`. Result type is
  `Record<string, V>` (the exact `Record<string, number>` for numbers).
* `Object.freeze` is not supported: it is a compile error with an explicit
  message (a freeze that does not enforce would mislead). `isFrozen` and
  `defineProperty` remain unknown members.

## Spread order

`{ ...a, b }` and object rest now copy integer-like keys first, in ascending
order, like JavaScript, and the spread result keeps its ordered-key view
instead of dropping it. Visible change: `JSON.stringify` and `for...in` of a
spread result that mixes integer and text keys now list the integers first.

## Destructuring in for-of headers and parameters

```ts
for (const [k, v] of Object.entries(o)) { ... }
for (let { id, n } of rows) { ... }
const names = pairs.map(([k, v]) => k);
function area({ w, h }: { w: number; h: number }) { return w * h; }
```

The parser introduces a synthetic variable (`$of_...`) or parameter (`$pat...`)
and prepends `const|let <pattern> = <synthetic>` to the body, so closures
capture a fresh binding per iteration and defaults (`[k, v = 0]`) and rest
work as in declarations. Constructors and accessors reject pattern
parameters; `for ([a, b] of x)` (no declaration) and `for...in` patterns are
not supported. Object patterns accept shorthand defaults (`{ a = 5 }`, RT-39) and
a default applies to `undefined` only, never to `null`; see
[`lexer-patterns-records.md`](lexer-patterns-records.md).

## Host exception

An uncaught script throw reaches the host as `TypeSharpScriptException`, still
an `InvalidOperationException` with the same `Message`, with the original
`TsThrownException` as `InnerException`. It carries a snapshot taken at the
throw: `ScriptClassName` (for example `Error` or `TypeError`; `null` for a
thrown primitive), `Name`, `ScriptMessage`, `Fields` (own fields in order as
CLR primitives, `Dictionary<string, object?>` and `object?[]`, at most six
levels and 1024 values) and `ThrownPrimitive`. `Invoke` and `InvokeAsync`
behave the same. Code that compared the exact type with
`Assert.Throws<InvalidOperationException>` must use `ThrowsAny` or the new type.

## Host dictionaries

`new TypeSharpRuntimeBuilder().HostDictionariesAsObjects()` marshals
`IDictionary<string, T>`, `IReadOnlyDictionary<string, T>` (so `Dictionary`,
`SortedDictionary`, `ExpandoObject`) and `TsDictionary<string, T>` returned by
host services as plain script objects of their entries (`null` stays `null`,
runtime-private keys are dropped). Default off: a dictionary is still a bag of
its CLR properties (`Count`, `Keys`, ...). Custom host functions marshal with
`Marshaller.FromManaged(value, builder.MarshalOptions)`. POCOs, lists, arrays
and dictionaries with non-string keys are unchanged. The result does not write
back, and deleting a key from it makes `Object.keys` refuse it (see above).

## Pending

* Array holes in patterns (`[a, , c]`) and object-pattern defaults in parameters (`({ a, b = 2 })`) are parser errors, in
  parameters and for-of headers alike (array defaults `[a = 1, b]` work).
* `(o as any).hasOwnProperty(k)`, `o!.hasOwnProperty(k)` and parenthesised receivers lower to the native like a plain path.
* Destructured bindings are `any`, so `for (const [n, h] of Object.entries(table))` with
  `table: Record<string, Fn>` gives an `any` handler; calling an `any` local or parameter now yields `any` (it used to
  be `void`, which broke `h(x)` in expressions). Precise element types for destructured tuples remain open (next item).
* Untracked objects that lost a key are refused; tracking the order from the first delete would remove the limit.
