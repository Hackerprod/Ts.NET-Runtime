# Reading an ordinary numeric record

Ts.NET recognizes the exact unqualified type `Record<string, number>` when it is
not shadowed by a user type declaration. This is a compiler-only type; there is
no built-in `Record` value or constructor. A non-generic alias can name the type:

```ts
type Counts = Record<string, number>;
let counts: Counts = { apples: 2, "green-pears": 5 };
const total: number = counts.apples + counts["green-pears"];
counts = { apples: total };
```

Use an ordinary object literal in an exact record context: an annotated
initializer, a typed argument or return, or a plain whole-value assignment.
An existing value of the same type can be copied or passed. Entries must have
ordinary static text names and numeric values that the binder can already
verify, such as numeric literals, supported numeric widening, and number-typed
variables or function results. Empty literals are accepted; use dot or direct
string-literal brackets to read entries you put there. A numeric static read
type does not guarantee that a key exists.

Computed and numeric-name entries, spreads, special or inherited slots,
computed selectors and optional or nullable/union receivers are outside this
support. So are writes to entries, compound whole-value assignments, and
increment, decrement, destructuring or deletion of record targets. Pre-bound
anonymous objects, classes and interfaces are not automatically treated as
numeric records. Use of other utility types, generic or mapped Record forms,
and TypeScript conformance are not implied.

Values use the same ordinary object representation as other object literals.
A genuine user-defined type named `Record` takes precedence. A same-named
ordinary value does not introduce or replace this type by itself.
