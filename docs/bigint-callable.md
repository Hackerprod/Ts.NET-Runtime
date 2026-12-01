# Native BigInt calls

The original lexical `BigInt` is a callable value. Its `asIntN` and `asUintN`
members are stable, detachable functions and do not consume a receiver.
A user function, class, or object with the same names keeps its own behavior.

For represented ordinary objects, the callable and both methods try
`valueOf` and then `toString`, with the original receiver and no positional
arguments. Only primitive results finish conversion. Arrays use bounded
recursive-structure join (with an iterative traversal); object elements try
`toString` before `valueOf`. This does not add prototype, boxing, proxy or
`Symbol.toPrimitive` facilities, or change unrelated numeric operators.

The statics convert the width before the value, even for width zero. A
number is allowed as the width, not as the BigInt value. Any index through
2⁵³−1 is accepted when no width-sized materialization is needed. Zero and
already-fitting values do not allocate width-sized storage. When wrapping is
necessary, the VM checks a conservative simultaneous scratch and retained
size against the live limit, plus a checked CLR shift bound and execution
budget, before allocating. A VM resource limit raises the existing host
execution failure, not a JavaScript RangeError for an otherwise valid width.
Temporary reservations are released even on a failed invocation.
