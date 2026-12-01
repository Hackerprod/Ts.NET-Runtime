# JSON.parse

`JSON.parse(text)` parses standard JSON into script values. There is no reviver.

## Input and errors

- The argument must be a primitive string, otherwise `TypeError`.
- The text may hold at most 1,048,576 UTF-16 code units and nest at most 64
  levels. Beyond either limit the call throws a catchable
  `RangeError("JSON.parse exceeds supported limits")`.
- Invalid JSON, comments, trailing commas and unpaired surrogates throw a
  catchable `SyntaxError("Invalid JSON document")`.
- Parsing is charged to the VM instruction and memory accounting like other
  native calls.

## Numbers

Every number token is a `Float64` (JS `number`), with one exception: an integer
token (no `.`, `e` or `E`, and not `-0`) that fits a `long` and has magnitude
above 2^53 becomes an exact `Int64`. Both carriers are the JS `number` class and
compare equal by value, so:

- ordinary JSON (integers up to 2^53, fractions, exponents) is unchanged;
- `JSON.parse(JSON.stringify(x)) === x` holds for any host `long`, for example a
  SteamID64 stored as a `long`;
- integers beyond the `long` range (`9223372036854775808`) stay `Float64` and
  round as in JavaScript;
- `-0` stays `Float64` `-0`.

A `ulong` is a `bigint`, not a number. `JSON.stringify` prints it as digits, and
the parsed number never equals it with `===`; compare with `BigInt(parsedId) === id`.
