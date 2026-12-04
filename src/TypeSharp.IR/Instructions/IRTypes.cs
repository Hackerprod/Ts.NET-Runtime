using TypeSharp.Semantics.TypeSystem;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("TypeSharp.VM")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("TypeSharp.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("TypeSharp.Hosting")]

namespace TypeSharp.IR;

internal static class TextEncoderOperand
{
    internal const string Construct = "<text-encoder>::construct";
    internal const string Encode = "<text-encoder>::encode";
}

internal static class UrlSearchParamsOperand
{
    internal const string Construct = "<url-search-params>::construct";
}

// No source identifier, managed qualification, or callable acquisition.
internal static class PromiseResolveOperand
{
    internal const string DirectCall = "<native Promise resolve>";
}

internal enum NumberSiteKind { None, CallNumber, ParseInt, ParseFloat, LoadNumber }

// RT-58: temporal dead zone of `let f = <arrow>`. Plain Builtins entries (no verifier rule, no image version).
internal static class TdzOperand
{
    internal const string Uninit = "Tdz::<uninit>"; // (name) -> sentinel
    internal const string Check = "Tdz::<check>";   // (value, name) -> value, or ReferenceError
}

// RT-87: unused string constant that marks an instance accessor function the VM dispatches by name
// ("Class::get:x" / "Class::set:x"). No opcode and no image version: images without the mark keep
// their previous behaviour.
internal static class AccessorOperand
{
    internal const string Dispatched = "\u0001TSNET.RT87/accessor";
    // Followed by the class name, on the accessors of a name that several modules declare: the table
    // neither dispatches that name nor inherits through it (the lineage row stays for `instanceof`).
    internal const string SharedPrefix = "\u0001TSNET.RT87/shared/";
}

// RT-97: the member call constants of an image. All start with a control character, outside the script
// grammar, and no instruction may name one as a call, load or allocation target.
internal static class MethodOperand
{
    internal const string Prefix = "\u0001TSNET.RT97/";
    // Unused constants that mark class methods: an instance method, a static method, and a method of a
    // class name that several declarations share, one of them with `extends` (the function of that name
    // may belong to another class, so a call site prefers what it resolved before).
    internal const string Instance = "\u0001TSNET.RT97/method";
    internal const string Static = "\u0001TSNET.RT97/static";
    internal const string SharedName = "\u0001TSNET.RT97/shared";
    // Unused constant that marks a function whose reads by name give the methods of a class instance:
    // images without it read them as before.
    internal const string ReadsByName = "\u0001TSNET.RT97/reads";
    // The name and first constant of the function that lists the classes a module declares. Each other
    // constant is a kind below followed by the class name.
    internal const string ClassTable = "\u0001TSNET.RT97/classes";
    // A table entry of its own kind, followed by "Class::m": a field of a subclass redeclares that
    // instance method, so a typed call of it finds the field of the object.
    internal const char FieldOverMethod = 'F';
    // A table entry followed by "Child<Base": the script base of a class of unknown base kind. Only
    // the redirect to a field follows it, to know that no class of the chain shares its name.
    internal const char FieldBase = 'P';
    internal const char FieldBaseSeparator = '<';
    // Extends nothing / extends the base its lineage row names / extends something no row can name /
    // the name is declared more than once.
    internal const char RootClass = 'R';
    internal const char DerivedClass = 'D';
    internal const char UnknownBaseClass = 'U';
    internal const char SharedClass = 'S';
    // Extends a class of the compilation that takes the name of a builtin Error without being one. A
    // lineage row naming it would make the runtime take the derived class for an Error, so it gets
    // none and its kind names the base: one digit per position in this list.
    private static readonly string[] ErrorNames =
        ["Error", "TypeError", "RangeError", "SyntaxError", "URIError", "EvalError", "ReferenceError"];
    internal static char ErrorNamedBaseClass(string baseName) => (char)('0' + Array.IndexOf(ErrorNames, baseName));
    internal static string? ErrorNamedBaseOf(char kind) =>
        (uint)(kind - '0') < (uint)ErrorNames.Length ? ErrorNames[kind - '0'] : null;
    // The CALL target of `super.m(...)`: the prefix, how the function is found, how the arguments
    // come, ':' and "Class::m". The first argument is always the receiver.
    internal const string SuperPrefix = "\u0001TSNET.RT97/super/";
    // The method of Class or of its nearest ancestor that declares it / exactly the function
    // "Class::m" / Error.prototype.toString.
    internal const char SuperWalk = 'W';
    internal const char SuperExact = 'X';
    internal const char SuperErrorText = 'E';
    // Positional arguments / the receiver and one array with the rest.
    internal const char SuperPositional = 'P';
    internal const char SuperSpread = 'S';
    internal static string Super(char find, bool spread, string target) =>
        $"{SuperPrefix}{find}{(spread ? SuperSpread : SuperPositional)}:{target}";
    // The CALL target of `super(...xs)`: the prefix and the function `super()` would name. Its two
    // arguments are the receiver and one array with the arguments.
    internal const string SpreadSuperPrefix = "\u0001TSNET.RT97/spread-super/";
    internal static string SpreadSuper(string target) => SpreadSuperPrefix + target;
    internal static bool IsSpreadSuper(string operand) => operand.StartsWith(SpreadSuperPrefix, StringComparison.Ordinal);
    internal static bool TryParseSpreadSuper(string operand, out string target)
    {
        target = IsSpreadSuper(operand) ? operand[SpreadSuperPrefix.Length..] : "";
        return target.IndexOf("::", StringComparison.Ordinal) > 0;
    }
    // The CALL target of a typed read of a method as a value: the prefix and the member name. Its two
    // arguments are the receiver and the declared method, which answers when the receiver cannot.
    internal const string MethodValuePrefix = "\u0001TSNET.RT97/value/";
    internal static string MethodValue(string member) => MethodValuePrefix + member;
    internal static bool IsMethodValue(string operand) => operand.StartsWith(MethodValuePrefix, StringComparison.Ordinal);
    internal static bool TryParseMethodValue(string operand, out string member)
    {
        member = IsMethodValue(operand) ? operand[MethodValuePrefix.Length..] : "";
        return member.Length != 0;
    }
    // The CALL target of a read of an interface method as a value: the prefix and the member name. Its
    // argument is the receiver, which is the value when it cannot tell whether it has the member.
    internal const string InterfaceReadPrefix = "\u0001TSNET.RT97/iface/";
    internal static string InterfaceRead(string member) => InterfaceReadPrefix + member;
    internal static bool IsInterfaceRead(string operand) => operand.StartsWith(InterfaceReadPrefix, StringComparison.Ordinal);
    internal static bool TryParseInterfaceRead(string operand, out string member)
    {
        member = IsInterfaceRead(operand) ? operand[InterfaceReadPrefix.Length..] : "";
        return member.Length != 0;
    }
    // The CALL target of `x.m?.(...)` and `x.m(...xs)`: the receiver, the member value read from it
    // and then the arguments, or one array with them. A method read as a value gets the receiver.
    internal const string ApplyPositional = "\u0001TSNET.RT97/apply/P";
    internal const string ApplySpread = "\u0001TSNET.RT97/apply/S";
    internal static bool IsApply(string operand) => operand is ApplyPositional or ApplySpread;
    // The CALL target of a typed call of a method without a body: the prefix and "Class::m". The
    // first argument is the receiver, whose class supplies the function.
    internal const string VirtualPrefix = "\u0001TSNET.RT97/virtual/";
    internal static string Virtual(string target) => VirtualPrefix + target;
    internal static bool IsVirtual(string operand) => operand.StartsWith(VirtualPrefix, StringComparison.Ordinal);
    internal static bool TryParseVirtual(string operand, out string member)
    {
        member = "";
        int at = operand.IndexOf("::", StringComparison.Ordinal);
        if (!IsVirtual(operand) || at <= VirtualPrefix.Length || at + 2 >= operand.Length)
            return false;
        member = operand[(at + 2)..];
        return true;
    }
    internal static bool IsSuper(string operand) => operand.StartsWith(SuperPrefix, StringComparison.Ordinal);
    internal static bool TryParseSuper(string operand, out char find, out bool spread, out string type, out string member)
    {
        find = default; spread = false; type = member = "";
        int start = SuperPrefix.Length + 3;
        if (!IsSuper(operand) || operand.Length <= start || operand[start - 1] != ':')
            return false;
        find = operand[start - 3];
        spread = operand[start - 2] == SuperSpread;
        int at = operand.IndexOf("::", start, StringComparison.Ordinal);
        if (find is not (SuperWalk or SuperExact or SuperErrorText) ||
            operand[start - 2] is not (SuperPositional or SuperSpread) || at <= start || at + 2 >= operand.Length)
            return false;
        type = operand[start..at];
        member = operand[(at + 2)..];
        return true;
    }
}

// Internal value operand, outside the script identifier grammar. Not a
// function name or a general builtin selector.
internal static class StringValueOperand
{
    internal const string Acquire = "<native String value>";
    internal const string ConstructBox = "String::<construct-box>";
    internal const string IsBox = "String::<is-box>";
    internal const string IsWellFormed = "String::<is-well-formed>";
    internal const string ToWellFormed = "String::<to-well-formed>";

    internal static string? WellFormedTarget(string selector) => selector switch
    {
        "isWellFormed" => IsWellFormed,
        "toWellFormed" => ToWellFormed,
        _ => null,
    };
    internal const string ObjectLiteral = "<ordinary object literal>";
}

// BigInt-only acquisition and ordered erased member references; none is a public target.
internal static class BigIntValueOperand
{
    internal const string Acquire = "<native BigInt value>";
    internal const string DirectCall = "<native BigInt call>";
    internal const string CanSelect = "BigInt::<can-select-member>";
    internal const string Invoke = "BigInt::<invoke-selected-member>";

    internal static bool IsSelector(string name) => name is "asIntN" or "asUintN";
    internal static int Arity(string name) => name switch { CanSelect => 2, Invoke => 3, _ => 0 };
}

// Date-only operands for the existing NEW_OBJECT and CALL opcodes.
// These spellings are outside the source class/member identifier grammar.
internal static class DateMemberOperand
{
    internal const string Construct = "Date::<construct-proven-builtin>";
    internal const string Select = "Date::<is-mutator-member>";
    internal const string Invoke = "Date::<invoke-mutator-member-reference>";

    internal const string SelectBare = "Date::<is-native-bare-member>";
    internal const string SelectValue = "Date::<is-native-value-member>";
    internal const string InvokeSelected = "Date::<invoke-selected-member-reference>";
    private const string LatePrefix = "Date::<late-local-reader>:";

    internal static bool IsLocalSelector(string name) => name is
        "getFullYear" or "getMonth" or "getDate" or "getDay" or "getHours" or
        "getMinutes" or "getSeconds" or "getMilliseconds" or "getTimezoneOffset";

    internal static string LateRead(string selector) => LatePrefix + selector;

    internal static string? LateSelector(string operand)
    {
        if (!operand.StartsWith(LatePrefix, StringComparison.Ordinal)) return null;
        string selector = operand[LatePrefix.Length..];
        return IsLocalSelector(selector) ? selector : null;
    }

    internal static int Arity(string name) => name switch
    {
        Select or SelectBare or SelectValue => 2,
        Invoke or InvokeSelected => 3,
        _ => 0,
    };
}

// Private acquisition names for LOAD_FUNC only, never script/linkage names.
internal static class DateStaticOperand
{
    internal const string Now = "<native Date.now value>";
    internal const string Parse = "<native Date.parse value>";
    internal const string Utc = "<native Date.UTC value>";

    internal static bool IsAcquisition(string name) => name is Now or Parse or Utc;
}

public enum Opcode
{
    // Arithmetic
    Add_I32, Add_I64, Add_U64, Add_F32, Add_F64, Add_Decimal,
    Sub_I32, Sub_I64, Sub_U64, Sub_F32, Sub_F64, Sub_Decimal,
    Mul_I32, Mul_I64, Mul_U64, Mul_F32, Mul_F64, Mul_Decimal,
    Div_I32, Div_I64, Div_U64, Div_F32, Div_F64, Div_Decimal,
    Mod_I32, Mod_I64, Mod_U64, Mod_F32, Mod_F64, Mod_Decimal,
    Neg_I32, Neg_I64, Neg_F32, Neg_F64, Neg_Decimal,

    // Bitwise
    And_I32, And_I64, And_U64,
    Or_I32, Or_I64, Or_U64,
    Xor_I32, Xor_I64, Xor_U64,
    Not_I32, Not_I64, Not_U64,
    Shl_I32, Shl_I64, Shl_U64,
    Shr_I32, Shr_I64, Shr_U64, Shr_U32,

    // Comparison
    CmpEq_I32, CmpEq_I64, CmpEq_U64, CmpEq_F32, CmpEq_F64, CmpEq_Decimal,
    CmpNe_I32, CmpNe_I64, CmpNe_U64, CmpNe_F32, CmpNe_F64, CmpNe_Decimal,
    CmpLt_I32, CmpLt_I64, CmpLt_U64, CmpLt_F32, CmpLt_F64, CmpLt_Decimal,
    CmpLe_I32, CmpLe_I64, CmpLe_U64, CmpLe_F32, CmpLe_F64, CmpLe_Decimal,
    CmpGt_I32, CmpGt_I64, CmpGt_U64, CmpGt_F32, CmpGt_F64, CmpGt_Decimal,
    CmpGe_I32, CmpGe_I64, CmpGe_U64, CmpGe_F32, CmpGe_F64, CmpGe_Decimal,

    // Logical
    And_Bool, Or_Bool, Not_Bool,

    // Loads
    LoadConst_I32,
    LoadConst_I64,
    LoadConst_U64,
    LoadConst_BigInt,
    LoadConst_F32,
    LoadConst_F64,
    LoadConst_Decimal,
    LoadConst_String,
    LoadConst_Regex,
    LoadConst_Bool,
    LoadConst_Null,
    LoadConst_Void,

    // Variables
    LoadLocal,
    StoreLocal,
    LoadGlobal,
    StoreGlobal,
    LoadArg,
    LoadThis,
    LoadField,
    StoreField,

    // Control flow
    Branch,
    BranchTrue,
    BranchFalse,

    // Functions
    Call,
    CallVirt,
    CallDynamic,
    CallDynamicArray,
    LoadFunc,
    MakeClosure,
    Return,
    ReturnVoid,

    // Dynamic semantics
    Pow_F64,
    CmpEq_Any,
    CmpNe_Any,
    CmpStrictEq_Any,
    CmpStrictNe_Any,
    TypeOf,

    // Object
    NewObject,
    CopyObjectFields,
    NewArray,
    ArrayAppend,
    ArrayAppendSpread,
    NewGenerator,
    NewMap,
    LoadElement,
    StoreElement,
    EnumerateKeys,
    ArraySliceFrom,
    ObjectRest,
    IterableValues,

    // Delete
    DeleteField,
    DeleteIndex,

    // Exception regions
    EnterTry,
    LeaveTry,

    // Cast/Convert
    Conv_I32_I64,
    Conv_I64_I32,
    Conv_I32_F64,
    Conv_F64_I32,
    Conv_I32_F32,
    Conv_F32_I32,
    Conv_U64_I64,
    Conv_I64_U64,
    Conv_U64_F64,
    Conv_F64_U64,
    Conv_U64_I32,
    Conv_I32_U64,
    Conv_F32_F64,
    Conv_F64_F32,

    // Async
    Await,

    // Special
    Nop,
    Throw,
    Yield,
    Pop,
    Dup,

    // String
    ConcatString,

    // Utilities
    TypeCheck,
    NullCheck,
    HasFieldLiteral,

    // Appended to preserve public Opcode enum values.
    LoadInvocationReceiver,
    GStart, GBlock, GEnter, GTransfer, GReturn, GEndFinally, GCallMember,
    NormalizeObjectRestKey, LoadObjectRestKey, ObjectRestComputed,
    LoadTemplateObject, LoadTemplateText, CheckTemplateReceiver, CallTemplateValue, CallTemplateMethod,
}

// Side-data holds exact emitted function identities; it is not an instruction operand.
internal sealed record Uint8SlotClassIR(string Owner, Uint8SlotClassIR? Base, byte Fields, byte Barriers,
    FunctionIR? ValueOf, FunctionIR? ToStringMethod, bool HasCandidate, byte Unresolved);

internal sealed record Uint8LengthClassIR(string Owner, Uint8LengthClassIR? Base, bool OpaqueBase,
    bool Barrier, FunctionIR? OwnGetter, FunctionIR? EffectiveGetter);

internal sealed record MathHookTargets(string Owner, FunctionIR? ValueOf, FunctionIR? Text);

// Dedicated private IR IDs. The existing public enum remains a complete
// compatibility contract; the private IDs cannot renumber a public member.
internal static class OrdinaryPlusIR
{
    internal const Opcode Add = (Opcode)((int)Opcode.CallTemplateMethod + 5);
}


internal static class DynNumericIR
{
    internal const Opcode Binary = (Opcode)((int)Opcode.CallTemplateMethod + 8);
    internal const Opcode Unary = (Opcode)((int)Opcode.CallTemplateMethod + 9);
    // Pseudo IR id used by IncrementAddOp for `any` slots; rewritten by AddStep.
    internal const Opcode StepAdd = (Opcode)((int)Opcode.CallTemplateMethod + 10);
    internal const Opcode StepSub = (Opcode)((int)Opcode.CallTemplateMethod + 11);
}

internal enum DynBinaryKind : byte { AddPlus = 0, Sub = 1, Mul = 2, Div = 3, Mod = 4, Lt = 5, Le = 6, Gt = 7, Ge = 8, StepAdd = 9, StepSub = 10 }
internal enum DynUnaryKind : byte { Neg = 0, CoerceBigInt = 1, TruncInt64 = 2, ToInt32 = 3 }
internal enum OrdinaryPlusFallback : byte
{
    Int64 = 0,
    Float64 = 1,
    Concat = 2,
}

internal static class TaggedIROpcodes
{
    internal const Opcode ResolveTemplateReference = (Opcode)((int)Opcode.CallTemplateMethod + 1);
    internal const Opcode CallTemplateReference = (Opcode)((int)Opcode.CallTemplateMethod + 2);
    internal const Opcode ResolveTypedDotTag = (Opcode)((int)Opcode.CallTemplateMethod + 3);
    internal const Opcode InvokeTypedDotTag = (Opcode)((int)Opcode.CallTemplateMethod + 4);
}

internal static class DeclaredClassIROpcodes
{
    internal const Opcode New = (Opcode)((int)Opcode.CallTemplateMethod + 7);
    internal const Opcode Test = (Opcode)((int)Opcode.CallTemplateMethod + 6);
}

internal sealed record DeclaredClassIR(string DisplayName, FunctionIR? Constructor);

// RT-12c: general `instanceof` by class link name (OperandObject), lineage read at run time.
internal static class ClassLineageIROpcodes
{
    internal const Opcode Test = (Opcode)((int)Opcode.CallTemplateMethod + 12);
}

// RT-55 stage 3b: receiver guard before a typed instance call; OperandObject = member name for the message.
internal static class NullishReceiverIROpcodes
{
    internal const Opcode Check = (Opcode)((int)Opcode.CallTemplateMethod + 13);
}

// RT-52: lazy for...of step; Operand0 = 0 open, 1 step, 2 value, 3 close.
internal static class IterIROpcodes
{
    internal const Opcode Op = (Opcode)((int)Opcode.CallTemplateMethod + 14);
}

internal readonly record struct ClassBaseIR(string Name, string Base);

internal readonly record struct TaggedMemberIR(string Key, FunctionIR Function, bool Getter);
internal sealed record TaggedReferenceIR(Instruction Allocation, IReadOnlyList<TaggedMemberIR> Members);

internal sealed record TypedDotTagIR(Instruction Invoke, FunctionIR Target, string Key, bool Getter);

public sealed class Instruction
{
    internal TypedDotTagIR? TypedDotTag { get; init; }
    internal FunctionIR? TypedDotGetterLoad { get; set; }
    internal TaggedReferenceIR? TaggedReference { get; set; }
    internal FunctionIR? TaggedCallableTarget { get; set; }
    internal Uint8LengthClassIR? Uint8LengthClass { get; set; }
    internal Uint8SlotClassIR? Uint8SlotClass { get; set; }
    internal MathHookTargets? MathHooks { get; set; }
    internal NumberSiteKind NumberSite { get; init; }
    internal bool IsDirectNativeBigInt { get; init; }
    internal bool IsDirectNativeString { get; init; }
    internal bool IsOrdinaryObjectLiteral { get; init; }
    internal bool AllowOrdinaryIndexKey { get; init; }
    internal bool AllowOrdinaryOwnDelete { get; init; }
    internal bool IsOrdinaryIn { get; init; }
    // RT-97: a LOAD_FIELD of a member the source reads, declared with a type a function can have.
    internal bool ReadsMember { get; init; }
    public Opcode Opcode { get; }
    public int Operand0 { get; set; }
    public int Operand1 { get; set; }
    public object? OperandObject { get; set; }
    public int Label { get; set; } = -1;

    public Instruction(Opcode opcode, int operand0 = 0, int operand1 = 0, object? operandObject = null)
    {
        Opcode = opcode;
        Operand0 = operand0;
        Operand1 = operand1;
        OperandObject = operandObject;
    }

    public override string ToString()
    {
        if (Opcode == TaggedIROpcodes.ResolveTemplateReference) return $"ResolveTemplateReference kind={Operand0}";
        if (Opcode == TaggedIROpcodes.CallTemplateReference) return $"CallTemplateReference args={Operand0}";
        if (Opcode == TaggedIROpcodes.ResolveTypedDotTag) return $"ResolveTypedDotTag {TypedDotTag?.Key}";
        if (Opcode == DeclaredClassIROpcodes.New) return $"NewDeclaredClass row={Operand0} args={Operand1}";
        if (Opcode == DeclaredClassIROpcodes.Test) return $"InstanceOfDeclaredClass row={Operand0}";
        if (Opcode == NullishReceiverIROpcodes.Check) return $"CheckReceiver '{OperandObject}'";
        if (Opcode == IterIROpcodes.Op) return $"IterOp {Operand0}";
        if (Opcode == ClassLineageIROpcodes.Test) return $"InstanceOfClass '{OperandObject}'";
        if (Opcode == TaggedIROpcodes.InvokeTypedDotTag) return $"InvokeTypedDotTag args={Operand0}";
        if (IsOrdinaryIn) return "HasOrdinaryIn";
        if (Opcode == OrdinaryPlusIR.Add) return $"AddOrdinaryPlus fallback={(OrdinaryPlusFallback)Operand0}";
        if (Opcode == DynNumericIR.Binary) return $"DynBinary {(DynBinaryKind)Operand0}";
        if (Opcode == DynNumericIR.Unary) return $"DynUnary {(DynUnaryKind)Operand0}";
        var operands = Opcode switch
        {
            Opcode.LoadConst_String => $"\"{OperandObject}\"",
            Opcode.LoadConst_BigInt => $"{OperandObject}n",
            Opcode.LoadConst_Bool => Operand0 == 1 ? "true" : "false",
            Opcode.LoadConst_Null => "null",
            Opcode.LoadLocal or Opcode.StoreLocal or Opcode.LoadArg => $"v{Operand0}",
            Opcode.LoadGlobal or Opcode.StoreGlobal => $"global#{Operand0}",
            Opcode.Branch or Opcode.BranchTrue or Opcode.BranchFalse => $"L{Operand0}",
            Opcode.Call or Opcode.CallVirt => $"method#{Operand0} args={Operand1}",
            Opcode.NewObject => $"type#{Operand0} args={Operand1}",
            Opcode.LoadField or Opcode.StoreField => $"field#{Operand0}",
            Opcode.HasFieldLiteral => OperandObject is string key ? $"'{key}'" : $"field#{Operand0}",
            _ when Operand0 != 0 || Operand1 != 0 => $"{Operand0}, {Operand1}",
            _ => ""
        };

        return string.IsNullOrEmpty(operands) ? Opcode.ToString() : $"{Opcode} {operands}";
    }
}

public sealed class BasicBlock
{
    public int Id { get; }
    public List<Instruction> Instructions { get; } = new();
    public List<int> Predecessors { get; } = new();
    public List<int> Successors { get; } = new();

    public BasicBlock(int id)
    {
        Id = id;
    }

    public Instruction LastInstruction => Instructions[^1];

    public bool EndsInBranch => Instructions.Count > 0 &&
        (LastInstruction.Opcode is Opcode.Branch or Opcode.Return or Opcode.ReturnVoid or Opcode.Throw
            or Opcode.GEnter or Opcode.GTransfer or Opcode.GReturn or Opcode.GEndFinally);

    internal GeneratorBlockOwner? GeneratorOwner { get; init; }
}

internal enum GeneratorBlockPhase { Outside, Try, Catch, Finally }

// A phase's parent never changes. Its generator-region owner is the block
// containing GEnter, not a byte offset until bytecode relocation.
internal sealed record GeneratorBlockOwner(int EnterBlock, GeneratorBlockPhase Phase, GeneratorBlockOwner? Parent)
{
    internal int Depth { get; } = (Parent?.Depth ?? 0) + 1;
}

public sealed class FunctionIR
{
    public string Name { get; }
    public List<ParameterInfo> Parameters { get; }
    public TsType ReturnType { get; }
    public List<BasicBlock> Blocks { get; } = new();
    public int LocalCount { get; set; }
    public bool IsAsync { get; set; }
    public bool IsGenerator { get; set; }
    // RT-87: the AccessorOperand mark of an instance accessor; null for every other function.
    internal string? AccessorMark { get; set; }
    internal bool IsStaticMethod { get; set; }
    internal bool IsSharedNameMethod { get; set; }
    // RT-97: reads of this function by a computed key, and whether it carries the by-name read mark.
    internal bool ReadsComputedKey { get; set; }
    internal bool ReadsMethodsByName { get; set; }
    internal bool IsInstanceMethod { get; set; }
    // RT-97: the class entries of the module's class table function; null for every other function.
    internal IReadOnlyList<string>? ClassTable { get; set; }
    internal bool UsesGeneratorRegions { get; set; }
    // Contains an optional chain guard: the bytecode compiler checks its stack joins (ChainDepthVerifier).
    internal bool HasOptionalChain { get; set; }
    internal GeneratorBlockOwner? GeneratorOwner { get; set; }
    // RT-73: try statements being generated (innermost last) and the try depth of each break/continue target.
    internal List<TryExitContext> TryStack { get; } = new();
    internal Dictionary<int, int> TargetTryDepth { get; } = new();

    // Names of variables captured from enclosing functions; their boxes are
    // installed by the VM after the declared parameters.
    public List<string> CapturedVariables { get; } = new();

    public FunctionIR(string name, TsType returnType, List<ParameterInfo> parameters)
    {
        Name = name;
        ReturnType = returnType;
        Parameters = parameters;
    }

    public BasicBlock CreateBlock()
    {
        var block = new BasicBlock(Blocks.Count) { GeneratorOwner = GeneratorOwner };
        Blocks.Add(block);
        return block;
    }
}

public sealed class ParameterInfo
{
    public string Name { get; }
    public TsType Type { get; }
    public bool IsRest { get; }

    public ParameterInfo(string name, TsType type, bool isRest = false)
    {
        Name = name;
        Type = type;
        IsRest = isRest;
    }
}

public sealed class ModuleIR
{
    public string Name { get; }
    public List<FunctionIR> Functions { get; } = new();
    public List<TsType> Types { get; } = new();
    internal IReadOnlyList<DeclaredClassIR> DeclaredClasses { get; set; } = [];
    // Null unless the module extends a class or uses general instanceof.
    internal IReadOnlyList<ClassBaseIR>? ClassBases { get; set; }
    public Dictionary<string, int> FunctionIndex { get; } = new();

    public ModuleIR(string name)
    {
        Name = name;
    }

    public int AddFunction(FunctionIR function)
    {
        int index = Functions.Count;
        Functions.Add(function);
        FunctionIndex[function.Name] = index;
        return index;
    }
}
