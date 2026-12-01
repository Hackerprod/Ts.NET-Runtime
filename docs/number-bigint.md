# number and bigint across the host boundary

The runtime has one JS `number` class and one `bigint` class, whatever carrier a
value uses.

| class | carriers | host .NET types |
| --- | --- | --- |
| `number` | Int32, Int64, Float32, Float64, Decimal | `int`, `short`, `ushort`, `byte`, `sbyte`, `uint`, `long`, `float`, `double`, `decimal` |
| `bigint` | UInt64, BigInt | `ulong`, `BigInteger` |

Script literals: an unsuffixed integer is Int32 or Int64 (`number`), `5i64` is
Int64, `5u64` is UInt64 (`bigint`), `5n` and `BigInt(x)` are BigInt. A host `long`
is typed `int64` (it was `bigint`); a script that annotated a host `long` result
as `bigint` no longer compiles. `Marshaller` carriers are unchanged, so hosts need
no change.

## Equality and ordering

- Strict equality (`===`, `!==`, `switch`, `indexOf`, `includes`, `SameValueZero`,
  script `Map`/`Set` keys) compares by value inside a class and is always false
  across classes: `hostLong() === 5.0` is true, `5n === 5` and
  `hostUlong() === 5` are false. Use `BigInt(x) === id`.
- Loose `==`/`!=` also crosses classes for integral values only: `5n == 5` is
  true, `5n == 1.5` and `5n == Infinity` are false (no throw).
- Relational operators compare exactly across all carriers: `5n < Infinity` is
  true; any comparison with `NaN` is false (except `!=`/`!==`).
- `typeof` of Int64 is `"number"`; UInt64 and BigInt are `"bigint"`.
  `is "int64"` matches Int64 only; `is "bigint"` matches UInt64 and BigInt.
- `Number.isInteger`/`isFinite` are true for Int64; `Number.isSafeInteger` is true
  up to 2^53-1. UInt64 and BigInt are not numbers for these checks.
- Script `Map`/`Set` keep UInt64 and BigInt in one bigint domain
  (`m.set(ul).get(76561198000000000n)` hits, `.get(76561198000000000)` misses).
  The legacy host-allocated `TsSet` key comparer is unchanged.

## Precision beyond 2^53

Int64 is exact and compared exactly. `hostLong(2^53+1) === hostDouble(2^53)` is
false and `Number(bl) === bl` is false for 2^53+1. A statically typed mixed
int/float comparison still widens to Float64, so the literal expression
`9007199254740993 === 9007199254740992.0` is true while the same values through
`any` operands are exact (false). This disagreement is known and documented.
`long` is not converted to `double` at the boundary, which would corrupt ids.

## Static widening of `int64` to `number`

An `int64` value (including any integer literal outside the int32 range and a
host `long` result) is assignable to `number`, as `int32` already was: params,
returns, fields, defaults, `Map<number, T>`, arrays. The carrier stays an exact
Int64. `uint64` and `bigint` never widen (`1n` to `number` is an error). The
join of `int64` and `number` in `a ?? b` and `c ? a : b` is `number`, so
`/` divides like JS. Static `number` arithmetic or comparison on values above
2^53 widens to Float64 and can lose precision (same caveat as above); a literal
above 2^53 is accepted and stays exact until such an operation.

## Arithmetic on `any`

Operators `+ - * / %`, `< <= > >=`, unary `-`, `++`/`--` and the compound
assignments on `any` operands follow JS: `3/2` is 1.5, `5/0` is `Infinity`,
`0/0` is `NaN`, `q=1.5; q++` is 2.5. Two new instructions, `DynBinary` and
`DynUnary` (bytecode v19), carry this; static `int64` code keeps integer division
and its "Division by zero" error. A module is written as v19 only when it uses
them; older artifacts keep the old `any` semantics until recompiled.

Result carriers: `Int32 + Int32` is Float64; `-`, `*`, `%` on Int32/Int64 pairs
give an exact Int64 (Float64 on overflow); `/` is Int64 when exact, else Float64;
`Int32++` stays Int32; Decimal stays Decimal. With a bigint-class operand the
result is a `bigint` (`ulong.Max + 1` no longer wraps); `/` and `%` by zero throw
a catchable `RangeError`, and mixing a bigint with a fraction, `NaN` or infinity
throws a catchable `TypeError`. String plus bigint concatenates the decimal text
(`"a" + 5n` is `"a5"`).

## Converting into `bigint` slots

A value typed `any`, `int32` or `int64` that enters a `bigint` slot becomes a
BigInt: function, method, accessor, constructor, generator and async parameters
(including host-entry arguments), `const`/`let` initializers, assignments to
locals, members and indexers, `return` in a `: bigint` function, object and array
literal elements with a `bigint` type, and class field initializers.

Not converted: a `float64`/`number` passed to a `bigint` parameter stays a number;
compound assignments, destructuring, `for..of` bindings, `as bigint` casts and
generic, union or `Promise<bigint>` slots keep the carrier (an Int64 stays a
number outside the covered sites).

## Unary operators on bigint (RT-26)

Unary `-` on a bigint-class operand (`bigint`, `uint64`, a bigint literal, or a
union containing one) yields a real `bigint`: `-5n` is `bigint` -5, `-0n` is `0n`,
`-5u64` is the bigint -5 and `-18446744073709551615n` is exact. `-uint64` is
therefore a `bigint`, never a `uint64` (`const y: uint64 = -x` is a compile
error). `~` on a `bigint` is a `bigint` (`~5n` is `-6n`). Asymmetry: `~uint64`
keeps the fixed-width 64-bit wrap (`~5u64` is 18446744073709551610) like the other
static `uint64` operators. `++`/`--` on a bigint slot (locals, globals, members,
array elements) stay bigint; this emits `DynBinary` step ops, so such modules
are written as v19. Not covered: `+x` on a bigint (JS throws `TypeError`, tracked
as RT-26c), `**` on bigint (RT-26b) and `~x` on `any` holding a bigint.

## Out of scope

Bitwise and shift operators on number-class `any` stay 64-bit (not JS ToInt32);
`>>>` and `**` on `any` are unchanged; methods called on number carriers from
`any` are unchanged; `JSON.stringify` prints UInt64 as digits and BigInt quoted.

## Release note

`ulong === long`/`number` is now false (JS semantics). Compare ids with
`BigInt(x) === id`. See also [`json-parse.md`](json-parse.md).
