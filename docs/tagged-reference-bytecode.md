# Tagged property reference execution (TSBC v12)

This path applies only to eligible *tag* expressions. Ordinary expression and
call lowering, named/detached tags, native String.raw loads and the established
R11 declared-method dot lane are unchanged. The R11 typed-dot shadow behavior
is not repaired by v12.

## Stack and evaluation

* **ResolveTemplateReference (0xCF, little-endian Int32 kind):**
  `[base, key] -> [base, selected]`, where kind 0 means dot (constant string)
  and kind 1 means computed. Code produces the base once and then the key
  expression once. Reject nullish bases before coercion. A plain object's
  supported key conversion and own dictionary probe happen once. An own Void,
  null or number is a real selection and does not fall through. An absent
  property can use the admitted getter or method only when the actual object
  carries the precise allocation-site seal and interpreter realm. A getter
  executes on the observed base and its return value is the selection. A
  computed declaration fallback is admitted only after a string key.
* Eligible erased computed Map references retain the R11 raw-selector guard
  and native property read before template acquisition. Both branches leave
  the same captured base and selected value; a true guard never reads
  backing entry storage. Typed Map entry access and ordinary reads are
  unchanged. This uses existing instructions and adds no wire fields.
* **CallTemplateReference (0xD0, little-endian Int32 logical argument count):**
  `[base, selected, template, substitutions...] -> [result]`. The count is
  `1..65536` and includes the template, not the base. Check callability here,
  after substitutions; a thrown getter/key or substitution is not caught by
  this handler. The frozen template is acquired through R11's existing site
  opcode and has the same image/site identity and charge rules.
* A managed ordinary function gets the observed base through the invocation
  receiver channel; lexical receiver captures are not rewritten. Verified
  managed instance callables separately get a ghost positional slot zero.
  A compiled member value has a proof only at an admitted exact LoadFunc
  site in a feature-bearing module; its original callable, including captures,
  is retained. A proof-backed getter frame can load its compiler-owned managed
  method even when a native function shares its display name; an ordinary
  frame keeps the stock native dispatch. Script never sees a replacement for
  an actual getter/own value.
  Old method/value opcodes and ABIs retain their original operands and effects.

Both operands are stack-verified, including in structured generators. No cached
selection survives its activation. The ordinary frame unwind releases the
receiver and selection, and the existing exception path handles throws.

## Proof and framing

The binder associates tagged-only references with completed symbols. Each
eligible computed class member or dot getter nominates a compiler-owned
concrete base and an allocation instruction, directly, from an exact
direct-new local, or from a direct unaliased call whose single terminal value
returns an exact new allocation or the exact symbol of a same-module let
initialized by that allocation. A mutable binding is never trusted as a
current-value proof. Loads of managed instance member values nominate an
actual compiler-owned method declaration; a spelling, annotated type or
public heap TypeName cannot add a proof.

Only images with the new reference opcodes use envelope 12 in place of 11.
The existing inner layout (including optional envelope 10) follows unchanged.
After the inner proof sections, v12 carries three little-endian Int32 counts
(group, selection, member-load). Entries are:

1. group: contiguous function start/count and a bounded UTF-8 link prefix;
2. selection: reference function/byte offset, allocation function/byte offset,
   member count, then each key, exact function ordinal, and getter flag byte;
3. member-load: producer function/byte offset and exact target function ordinal.

Text is strict UTF-8 preceded by an Int32 byte count, at most 4096 bytes; an
empty prefix is admitted for a standalone module. Rows and cumulative member
entries are bounded at 65,536 per table. The compiler emits stable function,
instruction and sorted member ordering. The reader gates new opcodes on 12
and validates the private rows on instruction boundaries, expected producer
kind, target ownership, image-local ordinal/group, exact selector and ABI
shape before returning an image. Old frames are parsed identically; old
readers are not expected to accept v12.

The linker relocates all rows through each module's actual function-to-clone
mapping and verifies its namespace/group before activation. A linked aggregate
can be serialized and directly executed after read; it is not a source module
to install again under a second linker namespace. Repeated Hosting invocations
share the installed image and interpreter realm while retaining separate
instruction/cancellation contexts. Allocation and callable seals do not retain
receivers, modules, or contexts. A reload/link creates fresh image proof
state; a different interpreter has a distinct realm. New private seal bytes
are charged only on a nominated object/callable; old template-cache and
native-accounting controls are unchanged.

## Typed public dot tags (TSBC v13)

An eligible concrete public instance method selected by the binder is still
the exact fallback. A tagged **dot** read on a plain actual object first probes
its own field table for presence, including null, Void, numbers, and ordinary
functions. A miss does not search a dynamic prototype or use the receiver's
declared or runtime class name. A selected noncallable throws only after all
substitutions succeed. Ordinary member accesses remain on their old route.

When the receiver's class redeclares the statically selected getter, the dot
getter lane runs the receiver's getter in an unproved frame
([`class-accessors.md`](class-accessors.md)).

The separate inactive dot getter lane calls the exact statically selected
getter once before acquiring the template. On a plain receiver an ordinary
returned function receives the original invocation receiver; a lexical
receiver is unchanged. Only a verified instance-method load in the actual
R13 getter frame can grant the managed phantom argument, with both live
execution-context and installed-image identity. Unproved detached methods,
nonplain native receivers, and the existing allocation-backed exact getter
route retain their previous handling; no runtime property/descriptor search
or getter-proof recovery is performed. Getter load evidence does not pass to
ordinary or helper frames. A carried, previously proved value must still
match its originating live context and image to invoke as an R13 reference.

The private resolve instruction (0xD1) leaves `[base, selected, receipt]`;
0xD2 consumes these and one or more logical template arguments. The receipt
is unobservable, does not retain the receiver or selected value, and matches only
its paired invoke. Sites retain the original frozen template cache identity.
The new envelope 13 prefixes the old v11 or v12 layout and appends a separate
bounded section: group, site, and getter-load counts; group ranges and link
prefixes; exact resolve function/offset, invoke offset, target ordinal, role
and public key; and exact getter load locations/target ordinals. Text is
strict UTF-8 with a 7-bit encoded byte length. Template descriptor code units
continue to use the prior raw UTF-16 encoding. Only real R13 sites emit this
envelope; loading old bytes does not grant new reference behavior or change
the original encoding. Linkage remaps each exact member through its source
module's clone ordinal, never via a global display-name search.
