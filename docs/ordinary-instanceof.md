# Ordinary declared-class `instanceof`

```ts
class Meter {}
class Gauge {}
export function main(): boolean {
    const meter = new Meter();
    return meter instanceof Meter && !(meter instanceof Gauge);
}
```

The operator checks the declaration attached to the live object. Two classes
can have identical members without being the same declaration. A direct
`new Meter()` or an inferred function-local `const` initialized directly by
that expression can supply the left operand. The const must be initialized by
an earlier direct statement of the same function body and must have an
unambiguous, uncaptured local slot. The right operand must directly
name an ordinary, unambiguous, non-exported class declared earlier in the
same module. Use the operator in the body of a top-level function declared
after the classes. The participating module may have inert declarations
and primitive literal initializers, but not executable top-level code.

This is a scoped language feature, not the JavaScript prototype protocol.
Inheritance, rebinding, constructor aliases or imports, class expressions,
arbitrary class values, type-only provenance, static members, prototype
changes and custom instance checks are outside this lane. Unsupported
operands receive a compile diagnostic. `instanceof` is contextual: it is an
operator only in the relational expression slot on the same source line as
the last token of its left operand. Its right operand may begin on the next
line. A next-line call named `instanceof`, a member named `instanceof`, and
other non-operator uses remain identifiers.

Compiled feature-bearing modules use bytecode version 18. An internal row
identifies each participating declaration within its original function
range. The row selects an existing constructor body by exact ordinal, if
one exists; a declaration without a body adds no executable entry, call or
frame. The identity is not a callable or a script-visible field. Linking
preserves distinct declaration rows for separate modules, even when their
class names match. Modules without the feature retain their previous format.
