# number and bigint across the host boundary

The runtime has one JS `number` class and one `bigint` class, whatever carrier a
value uses.

| class | carriers | host .NET types |
| --- | --- | --- |
| `number` | Int32, Int64, Float32, Float64, Decimal | `int`, `short`, `ushort`, `byte`, `sbyte`, `uint`, `long`, `float`, `double`, `decimal` |
| `bigint` | UInt64, BigInt | `ulong`, `BigInteger` |

Script literals: an unsuffixed integer is Int32 or Int64 (`number`), `5i64` is
Int64, `5u64` is UInt64 (`bigint`), `5n` and `BigInt(x)` are BigInt. A host `long`
is typed `int64`; annotating it as `bigint` in a script does not compile.
`Marshaller` carriers are unchanged.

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
  The host-allocated `TsSet` key comparer is unchanged.

## Precision beyond 2^53

Int64 is exact and compared exactly; a `long` is not converted to `double` at the
boundary. Limit: a statically typed mixed int/float comparison widens to Float64,
so `9007199254740993 === 9007199254740992.0` is true while the same values through
`any` operands compare exactly (false). Static `number` arithmetic or comparison on
values above 2^53 also widens to Float64 and can lose precision; a literal above
2^53 is accepted and stays exact until such an operation.

## Static widening of `int64` to `number`

An `int64` value (including any integer literal outside the int32 range and a
host `long` result) is assignable to `number`, as `int32` is: params, returns,
fields, defaults, `Map<number, T>`, arrays. The carrier stays an exact Int64.
`uint64` and `bigint` never widen (`1n` to `number` is an error). The join of
`int64` and `number` in `a ?? b` and `c ? a : b` is `number`, so `/` divides like JS.

## Arithmetic on `any`

Operators `+ - * / %`, `< <= > >=`, unary `-`, `++`/`--` and the compound
assignments on `any` operands follow JS: `3/2` is 1.5, `5/0` is `Infinity`,
`0/0` is `NaN`, `q=1.5; q++` is 2.5. The instructions `DynBinary` and `DynUnary`
(bytecode v19) carry this; a module is written as v19 only when it uses them, and
older artifacts keep the old semantics until recompiled.

Static `/` and `%` on two integer-typed operands (int8..int32, uint8..uint32,
int64, integer literals) follow the same rules: the expression is typed `number`,
`7 / 2` is 3.5, `x / 0` is Infinity, -Infinity or NaN, `x % 0` is NaN, and
`-4 % 2` is -0 (printed "0"). Only `bigint`/`uint64` divide as integers (and throw
on zero). `float32 / 0` is IEEE.

Source-breaking: assigning a `/` or `%` result to an explicit `int32`/`int64`
needs `(a / b) | 0`, `>> 0`, `~~x` or `as int32`/`as int64`. `as int32` on a
`number` is ToInt32, `as int64` truncates toward zero; casts from `int64`, `any`,
`uint32` and to other types are no-ops. Bitwise operators apply ToInt32 (wrap
modulo 2^32) and are typed `number`; with `int64` operands they keep all 64 bits
(`const x = 3000000000; x | 0` is 3000000000, JS gives -1294967296). On `any`,
bitwise operators and shifts keep 64-bit width and `>>>` and `**` are unchanged.
Inferred integer members and elements (`{n: 9}`, `[9]`) with `/=` or `%=` are
compile errors; declare them as `number` (`const a: number[] = [9]`).

### Host boundary

An exact script result (Int64 carrier) or a `number` (Float64) converts to
`int`/`uint`/`short`/`ushort`/`byte`/`sbyte` (fractions truncate toward zero). NaN,
Infinity or an out-of-range value throws `OverflowException` to .NET callers and a
catchable `RangeError` when a script passes it to a host function. The outcome
depends on the value's carrier, not only its numeric value, because the legacy
conversions are kept:

| Argument | Carrier | Host parameter | Result |
| --- | --- | --- | --- |
| `300` | Int32 | `byte` | 44 (legacy wrap; same for `short`/`ushort`/`sbyte`) |
| `600 / 2` | Int64 | `byte` | `RangeError` |
| `0 - 1` | Int32 | `uint` | 4294967295 (legacy wrap) |
| `-1` (literal) | Float64 | `uint` | `RangeError` |
| `4294967296 / 1` | Int64 | `uint` | 0 (legacy unchecked wrap) |

A `float32` that cannot be represented converts to 0. `long`/`ulong` conversions of
non-finite or out-of-range doubles saturate. Limit: host narrowing is not unified
across carriers, and a `-1` literal is Float64 (it behaves differently from `0 - 1`).

Result carriers: `Int32 + Int32` is Float64; `-`, `*`, `%` on Int32/Int64 pairs
give an exact Int64 (Float64 on overflow); `/` is Int64 when exact, else Float64;
`Int32++` stays Int32; Decimal stays Decimal. With a bigint-class operand the
result is a `bigint` (`ulong.Max + 1` does not wrap); `/` and `%` by zero throw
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
generic, union or `Promise<bigint>` slots keep the carrier.

## Unary operators on bigint

Unary `-` on a bigint-class operand (`bigint`, `uint64`, a bigint literal, or a
union containing one) yields a real `bigint`: `-5n`, `-0n` is `0n`, `-5u64` is the
bigint -5 and `-18446744073709551615n` is exact. `-uint64` is a `bigint`, never a
`uint64` (`const y: uint64 = -x` is a compile error). `~` on a `bigint` is a
`bigint` (`~5n` is `-6n`); `~uint64` keeps the fixed 64-bit wrap (`~5u64` is
18446744073709551610). `++`/`--` on a bigint slot stay bigint (they emit
`DynBinary`, so the module is v19). Not covered: `+x` on a bigint (JS throws
`TypeError`), `**` on bigint and `~x` on `any` holding a bigint.

## Other notes

Methods called on number carriers from `any` are unchanged. `JSON.stringify` prints
UInt64 as digits and BigInt quoted. `ulong === long`/`number` is false (JS
semantics): compare ids with `BigInt(x) === id`. See also
[`json-parse.md`](json-parse.md).

## Number to string is culture-invariant

Every number-to-string conversion (concatenation, template literals, `String()`,
`JSON.stringify`, `Array#join`, console, object keys, error messages, binder
diagnostics) uses `TypeSharp.Syntax.NumberFormatting` (ECMAScript Number::toString:
shortest round-trip digits, `1e+21`, `1e-7`, `-0` -> `0`, `Infinity`, `NaN`) and
`InvariantCulture` for the other carriers (`decimal` keeps its scale: `3.7500`). The
host culture never changes script output.

Limit: the digits of a `float32` depend on the path. Template literals, `join` and
object keys print the float's own shortest digits (`0.3`); concatenation on an `any`
operand, `String()`, `JSON.stringify`, console and `parseFloat` print the exactly
widened double (`0.30000001192092896`). `CA1305` is not enabled as an error.

To force a culture when running the tests, the test projects read `RT33_CULTURE`:
`RT33_CULTURE=sv-SE dotnet test tests/TypeSharp.VM.Tests`.
