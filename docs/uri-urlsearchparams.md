# URI functions and URLSearchParams

Added by RT-07. Declarations live in `templates/standard-ts/types/typesharp-runtime.d.ts`.

## encodeURIComponent, encodeURI, decodeURIComponent, decodeURI

ECMA-262 semantics.

- Encoding is UTF-8 with uppercase hex. A lone surrogate throws `URIError`.
- Decoding is strict: stray continuation bytes, overlong forms, surrogates,
  code points above U+10FFFF, truncated sequences and `%` without two hex digits
  throw `URIError("URI malformed")`.
- `decodeURI` leaves the original `%XX` text (case preserved) for the single-byte
  reserved characters `; / ? : @ & = + $ , #`. Multibyte sequences are always decoded.
- Arguments go through ToString: `encodeURIComponent(undefined)` is `"undefined"`,
  `null` is `"null"`.
- The result is checked against the memory limit and throws `RangeError` beyond it.
  Work is linear in the input length.
- `new URIError("x")` has `name` and `message`. Read them through `any` (for
  example `catch (e: any)`); `instanceof URIError` is unsupported, as for the other
  builtin errors.

## URLSearchParams

Constructor argument: nothing or `undefined` (empty), a string (one leading `?` is
stripped), a record (integer-like keys ascending first, then insertion order),
an array of `[name, value]` pairs (any other length throws `TypeError`), or another
`URLSearchParams` (independent copy). `null` parses as the text `"null"`.
A `Map` is read as its `[key, value]` entries.

- Parsing: empty segments are skipped, the first `=` splits, `+` is a space,
  percent decoding is lossy UTF-8 (`%FF` becomes U+FFFD, a `%` not followed by two
  hex digits stays literal). It never throws.
- Serialization: only `A-Za-z0-9*-._` stay literal, space is `+`, everything else is
  percent encoded (`'~!()` included). Lone surrogates become `%EF%BF%BD`.
- `'' + params`, `${params}` and `String(params)` give the query string.
- Method arguments are converted with ToString. `delete(name, undefined)` and
  `has(name, undefined)` mean "value absent". `get` returns `null` when missing.
- `size` is a read-only property.
- `sort()` is stable and compares UTF-16 code units.
- Each stored pair is charged to the heap (64 bytes plus 2 per UTF-16 unit) and the
  count is capped at 2^24; exceeding the memory limit throws `RangeError`. Deleting
  pairs does not refund the charge.

### Iteration: snapshots

`keys()`, `values()` and `entries()` return arrays taken at the call, not live
iterators; later changes to the params are not visible in them. `for (const e of p)`,
`[...p]` and `Array.from(p)` also yield a snapshot of `[name, value]` arrays.
`forEach(cb)` is live: it walks the list by index, so pairs appended during the
walk are visited. The callback receives `(value, key, parent)`.

`for (const [k, v] of p)` does not parse (parser limitation); use `e[0]` and `e[1]`.

### JSON.stringify

`JSON.stringify(params)` is `{}` (the state is hidden, there are no own fields),
matching Node. Use `params.toString()` or loop over `entries()`.

## Shadowing rule

A user declaration with the same name wins:

- top-level `function encodeURIComponent|encodeURI|decodeURIComponent|decodeURI`
  replaces the builtin for calls in that program;
- `class URLSearchParams { ... }` replaces the builtin class (the `new` is not
  marked as native);
- `class URIError` is an ordinary user class.

The decision is made per call site at compile time, not by a runtime name probe.
Builtin calls carry their own operands (`$uri::encodeURIComponent`,
`URLSearchParams::<native>get`, ...), so a user declaration in one module (private or
exported) never changes what other modules call. A user function with one of these
names is an ordinary function: private copies in several modules stay separate and an
imported one wins in the importing module. A `class URIError` or `class URLSearchParams`
declared in one module still shares the global class-name namespace with the others, as
every user class does.

Hand-rolled helpers with those names therefore keep working. Native calls throw
`URIError` where a lenient helper did not, so remove helpers deliberately.

## Known issues

- The shadowing fix covers only these names. `parseFloat`, `parseInt`, `isNaN`,
  `isFinite` and similar builtins still win over a user function of the same name,
  silently. The same one-line condition in the VM call path (skip the builtin when
  `module.FunctionIndex` contains the name) would fix it.
- A user class named `URLSearchParams` that lacks a builtin member name and is
  called through it reaches the native kernel and throws `TypeError("Illegal invocation")`.
- `URIError` thrown by natives is a plain object with `name` and `message`; no stack
  and no `instanceof`.
- The `.d.ts` declares `URIError.message`, but a variable typed `URIError` does not
  bind `.message`; type the variable as `any`.
- No live iterator objects, no `Symbol.iterator`, no `URL`.
