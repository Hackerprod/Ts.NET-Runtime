# Numeric enum member reads

Declare an ordinary top-level enum before the code that reads it, in the
same source file:

```typescript
enum Mode { Off, Idle, Active }
export function main(): number { return Mode.Active; } // 2
```

A first omitted initializer is zero, and following omitted initializers
increment the preceding value. A plain decimal integer from 0 through
2147483647 (inclusive) resets the sequence. For example,
`enum Code { First = 7, Second, Reset = 3, Next }` has values 7, 8, 3
and 4. A reset may follow the maximum, but an omitted successor may not.
Grouping parentheses around a literal are fine; leading zeros other than
the single spelling `0`, signs, separators, alternate radices and other
initializer expressions are not. Every member must be supported, and
names must be unique within the declaration. Duplicate top-level enum
declarations of the same name are not supported.

Direct named reads produce ordinary numbers, not enum-typed numbers or
runtime enum objects. Lexical shadowing applies as usual. Only local,
unprefixed declarations that do not export a value qualify (a type-only
export list does not export a value). There is no forward value binding,
module import/re-export support for enum values, first-class enum value
or alias, optional/computed/reverse access, or member mutation. Enum type
annotations and assignability retain their existing rules.
