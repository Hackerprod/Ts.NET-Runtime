using System.Buffers.Binary;
using System.Text;
using TypeSharp.IR;
namespace TypeSharp.VM.Bytecode;

public sealed class BytecodeVerificationException : Exception
{
    public BytecodeVerificationException(string message) : base(message) { }
}

public static partial class BytecodeVerifier
{
    public static void Verify(BytecodeModule module) => VerifyCore(module, collectObjectKeys: false);

    internal static bool VerifyAndSelectObjectKeys(BytecodeModule module) =>
        VerifyCore(module, collectObjectKeys: true);

    private static bool VerifyCore(BytecodeModule module, bool collectObjectKeys)
    {
        ArgumentNullException.ThrowIfNull(module);
        bool objectKeys = false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var function in module.Functions)
        {
            if (!names.Add(function.Name))
                Fail(function, "duplicate function name");
            if (function.ParameterCount < 0 || function.LocalCount < 0)
                Fail(function, "invalid parameter/local counts");
            if (function.RestParameterIndex < -1 || function.RestParameterIndex >= function.ParameterCount)
                Fail(function, "invalid rest parameter index");
            if (function.RestParameterIndex >= 0 && function.RestParameterIndex != function.ParameterCount - 1)
                Fail(function, "rest parameter must be the last parameter");
            if (function.Name.Contains(MethodOperand.Prefix, StringComparison.Ordinal) && !ClassMethods.IsClassTable(function))
                Fail(function, "reserved function name");
            VerifyFunctionCore(function, collectObjectKeys, ref objectKeys);
        }
        bool dotOpcodes = module.Functions.Any(f => HasTypedDotOpcode(f.Instructions));
        if (dotOpcodes != (module.TypedDotTags != null))
            throw new BytecodeVerificationException("Typed dot instructions require exact site provenance");
        module.TypedDotTags?.Verify(module);
        VerifyDeclaredClasses(module);
        module.ClassLineage?.Verify();
        VerifyMathHookSites(module);
        VerifyNumberSites(module);
        VerifyStringSites(module);
        module.Uint8LengthOrigins?.Verify();
        module.Uint8SlotOrigins?.Verify();
        if (module.TaggedReferences != null)
        {
            if (!HasTaggedReferenceExtension(module))
                throw new BytecodeVerificationException("Tagged origins require reference instructions");
            module.TaggedReferences.Verify(module);
        }
        return objectKeys;
    }

    internal static bool IsDeclaredClassOpcode(byte op) => op is Opcodes.NewDeclaredClass or Opcodes.InstanceOfDeclaredClass;

    private static void VerifyDeclaredClasses(BytecodeModule module)
    {
        var rows = module.DeclaredClasses;
        if (rows != null && rows.Count is < 1 or > DeclaredClassRow.MaxRows)
            throw new BytecodeVerificationException("Invalid declared class row count");

        // Every row belongs to exactly one nonoverlapping origin unit. Group
        // shapes may repeat, but row identity is never grouped by spelling.
        var groups = new Dictionary<(int Start, int Count), (HashSet<string> Names, string? Prefix)>();
        if (rows != null)
        {
            const string linkedImagePrefix = "generation-";
            bool linked = module.Name.StartsWith(linkedImagePrefix, StringComparison.Ordinal) &&
                int.TryParse(module.Name.AsSpan(linkedImagePrefix.Length), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out _);
            foreach (var row in rows)
            {
                if (row.Start < 0 || row.Count <= 0 || row.Count > module.Functions.Length - row.Start ||
                    !linked && (row.Start != 0 || row.Count != module.Functions.Length) ||
                    !IsMathHookOwner(row.DisplayName) || row.DisplayName is "TextEncoder" or "Record" ||
                    MathHookUtf8.GetByteCount(row.DisplayName) > DeclaredClassRow.MaxDisplayBytes)
                    throw new BytecodeVerificationException("Invalid declared class origin or display");
                var key = (row.Start, row.Count);
                if (!groups.TryGetValue(key, out var origin))
                    groups.Add(key, origin = (new(StringComparer.Ordinal), null));
                if (!origin.Names.Add(row.DisplayName))
                    throw new BytecodeVerificationException("Duplicate declaration in origin");
                var ordinaryName = row.DisplayName + "::.ctor";
                if (row.CtorOrdinal == -1)
                {
                    // A missing body must not silently change incumbent NEW_OBJECT
                    // behavior either inside the origin or after linking.
                    if (module.FunctionIndex.ContainsKey(ordinaryName))
                        throw new BytecodeVerificationException("Declared class without body has a conflicting ordinary constructor");
                    continue;
                }
                if (row.CtorOrdinal < row.Start || row.CtorOrdinal - row.Start >= row.Count)
                    throw new BytecodeVerificationException("Declared constructor is outside its origin");

                var body = module.Functions[row.CtorOrdinal];
                if (body.IsGenerator || body.IsAsync || body.ParameterCount < 1 || body.RestParameterIndex == 0)
                    throw new BytecodeVerificationException("Invalid ordinary constructor calling convention");
                // The ordinal selected the exact body above. Its spelling only
                // qualifies it; never discover or substitute a body by suffix.
                if (body.Name != ordinaryName)
                {
                    const string marker = "$module_";
                    string suffix = "_" + ordinaryName;
                    if (!linked ||
                        !body.Name.StartsWith(marker, StringComparison.Ordinal) ||
                        !body.Name.EndsWith(suffix, StringComparison.Ordinal) ||
                        body.Name.Length <= marker.Length + suffix.Length)
                        throw new BytecodeVerificationException("Invalid declaration constructor name");
                    string prefix = body.Name[marker.Length..^suffix.Length];
                    if (!prefix.All(c => char.IsLetterOrDigit(c) || c == '_') ||
                        origin.Prefix is not null && origin.Prefix != prefix)
                        throw new BytecodeVerificationException("Inconsistent linked declaration constructor qualification");
                    groups[key] = (origin.Names, prefix);
                }
            }

            int previousEnd = 0;
            foreach (var range in groups.Keys.OrderBy(x => x.Start))
            {
                if (range.Start < previousEnd)
                    throw new BytecodeVerificationException("Overlapping declared class origins");
                previousEnd = range.Start + range.Count;
            }
        }
        var used = rows == null ? [] : new bool[rows.Count];
        for (int i = 0; i < module.Functions.Length; i++)
        {
            var function = module.Functions[i];
            var code = function.Instructions;
            for (int at = 0; at < code.Length; at += OpcodeFormats.InstructionSize(code[at]))
            {
                if (!IsDeclaredClassOpcode(code[at])) continue;
                int index = ReadInt32(code, at + 1);
                if (rows == null || (uint)index >= (uint)rows.Count)
                {
                    Fail(function, "invalid declared class row reference");
                    break;
                }
                var row = rows[index];
                if (i < row.Start || i - row.Start >= row.Count)
                    Fail(function, "declared class row used outside its origin");
                used[index] = true;
            }
        }
        if (used.Contains(false))
            throw new BytecodeVerificationException("Unused declared class row");
    }

    internal static bool IsTypedDotOpcode(byte op) => op is Opcodes.ResolveTypedDotTag or Opcodes.InvokeTypedDotTag;

    private static bool HasTypedDotOpcode(byte[] code)
    {
        for (int at = 0; at < code.Length; at += OpcodeFormats.InstructionSize(code[at]))
            if (IsTypedDotOpcode(code[at])) return true;
        return false;
    }

    internal const int MaxStringSiteEntries = 1_000_000;

    internal static int ValidateStringSiteInstruction(BytecodeFunction function, StringCallSite site)
    {
        int size = OpcodeFormats.InstructionSize(Opcodes.Call);
        var code = function.Instructions;
        int offset = site.OpcodeOffset;
        if ((uint)offset >= (uint)code.Length || code.Length - offset < size || code[offset] != Opcodes.Call)
            throw new BytecodeVerificationException("Invalid String site instruction");
        int selector = ReadInt32(code, offset + 1);
        if ((uint)selector >= (uint)function.StringConstants.Length ||
            !string.Equals(function.StringConstants[selector], "String", StringComparison.Ordinal))
            throw new BytecodeVerificationException("Invalid String site selector");
        return size;
    }

    private static void VerifyStringSites(BytecodeModule module)
    {
        if (module.StringCallSites.Count > MaxStringSiteEntries)
            throw new BytecodeVerificationException("Invalid String site count");
        int priorFunction = -1, priorOffset = -1, cursor = 0;
        foreach (var site in module.StringCallSites)
        {
            if ((uint)site.FunctionOrdinal >= (uint)module.Functions.Length ||
                site.OpcodeOffset < 0 || site.FunctionOrdinal < priorFunction ||
                site.FunctionOrdinal == priorFunction && site.OpcodeOffset <= priorOffset)
                throw new BytecodeVerificationException("Invalid String site order or owner");
            if (site.FunctionOrdinal != priorFunction) cursor = 0;
            var function = module.Functions[site.FunctionOrdinal];
            var code = function.Instructions;
            while (cursor < site.OpcodeOffset && cursor < code.Length)
                cursor += OpcodeFormats.InstructionSize(code[cursor]);
            if (cursor != site.OpcodeOffset)
                throw new BytecodeVerificationException("String site is not an instruction boundary");
            ValidateStringSiteInstruction(function, site);
            priorFunction = site.FunctionOrdinal;
            priorOffset = site.OpcodeOffset;
        }
    }

    internal const int MaxNumberSiteEntries = 1_000_000;

    internal static string? NumberSiteSelector(NumberSiteKind kind) => kind switch
    {
        NumberSiteKind.CallNumber or NumberSiteKind.LoadNumber => "Number",
        NumberSiteKind.ParseInt => "Number::parseInt",
        NumberSiteKind.ParseFloat => "Number::parseFloat",
        _ => null
    };

    internal static int ValidateNumberSiteInstruction(BytecodeFunction function, NumberCallSite site)
    {
        var opcode = site.Kind == NumberSiteKind.LoadNumber ? Opcodes.LoadFunc : Opcodes.Call;
        int size = OpcodeFormats.InstructionSize(opcode);
        var code = function.Instructions;
        if ((uint)site.OpcodeOffset >= (uint)code.Length || code.Length - site.OpcodeOffset < size ||
            code[site.OpcodeOffset] != opcode || NumberSiteSelector(site.Kind) is not string expected)
            throw new BytecodeVerificationException("Invalid Number site instruction");
        int selector = ReadInt32(code, site.OpcodeOffset + 1);
        if ((uint)selector >= (uint)function.StringConstants.Length ||
            !string.Equals(function.StringConstants[selector], expected, StringComparison.Ordinal))
            throw new BytecodeVerificationException("Invalid Number site selector");
        return size;
    }

    private static void VerifyNumberSites(BytecodeModule module)
    {
        if (module.NumberCallSites.Count > MaxNumberSiteEntries)
            throw new BytecodeVerificationException("Invalid Number site count");

        int priorFunction = -1, priorOffset = -1, cursor = 0;
        foreach (var site in module.NumberCallSites)
        {
            if ((uint)site.FunctionOrdinal >= (uint)module.Functions.Length ||
                site.OpcodeOffset < 0 || site.FunctionOrdinal < priorFunction ||
                site.FunctionOrdinal == priorFunction && site.OpcodeOffset <= priorOffset)
                throw new BytecodeVerificationException("Invalid Number site order or owner");

            if (site.FunctionOrdinal != priorFunction) cursor = 0;
            var function = module.Functions[site.FunctionOrdinal];
            var code = function.Instructions;
            while (cursor < site.OpcodeOffset && cursor < code.Length)
                cursor += OpcodeFormats.InstructionSize(code[cursor]);
            if (cursor != site.OpcodeOffset)
                throw new BytecodeVerificationException("Number site is not an instruction boundary");

            ValidateNumberSiteInstruction(function, site);
            priorFunction = site.FunctionOrdinal;
            priorOffset = site.OpcodeOffset;
        }
    }

    internal const int MaxMathHookEntries = 1_000_000;
    internal const int MaxMathHookOwnerBytes = 1_000_000;
    internal static readonly UTF8Encoding MathHookUtf8 = new(false, true);

    internal static bool IsMathHookOwner(string owner)
    {
        if (owner == null || owner.Length == 0 || owner.Length > MaxMathHookOwnerBytes || owner[0] == '\uFEFF' ||
            owner.Contains('.') || owner.Contains(':') || owner.StartsWith("$class_expr_", StringComparison.Ordinal) ||
            owner is "Unknown" or "$Box" or "Object" or "Error" or "RangeError" or "TypeError" or "URIError" or
                "Array" or "ReadonlyArray" or "ArrayBuffer" or "Uint8Array" or "Uint8ClampedArray" or
                "Map" or "Set" or "Date" or "RegExp" or "Promise" or "Function" or "Generator" or
                "Boolean" or "BigInt" or "Symbol" or "Math" or "Number" or "String" or "JSON" or "console" or "Console" or "List")
            return false;
        try { return MathHookUtf8.GetByteCount(owner) is > 0 and <= MaxMathHookOwnerBytes; }
        catch (EncoderFallbackException) { return false; }
    }

    private static void VerifyMathHookSites(BytecodeModule module)
    {
        var sites = module.MathHookSites;
        if (sites.Count == 0) return;
        if (sites.Count > MaxMathHookEntries)
            throw new BytecodeVerificationException("Invalid Math hook site count");

        int priorFunction = -1, priorOffset = -1, cursor = 0;
        foreach (var site in sites)
        {
            if (site.AllocationFunction < 0 || site.AllocationFunction >= module.Functions.Length ||
                site.OpcodeOffset < 0 || site.AllocationFunction < priorFunction ||
                site.AllocationFunction == priorFunction && site.OpcodeOffset <= priorOffset ||
                !IsMathHookOwner(site.Owner) || site.ValueOfFunction == site.ToStringFunction)
                throw new BytecodeVerificationException("Invalid Math hook site");

            if (site.AllocationFunction != priorFunction) cursor = 0;
            var function = module.Functions[site.AllocationFunction];
            var code = function.Instructions;
            // The normal verifier has already proved opcode widths and operands.
            while (cursor < site.OpcodeOffset && cursor < code.Length)
                cursor += OpcodeFormats.InstructionSize(code[cursor]);
            if (cursor != site.OpcodeOffset || cursor >= code.Length || code[cursor] != Opcodes.NewObject ||
                function.StringConstants[ReadInt32(code, cursor + 1)] != site.Owner)
                Fail(function, "Math hook site is not its declared allocation");
            CheckMathTarget(module, site.ValueOfFunction, site.Owner, "valueOf");
            CheckMathTarget(module, site.ToStringFunction, site.Owner, "toString");
            priorFunction = site.AllocationFunction;
            priorOffset = site.OpcodeOffset;
        }
    }

    private static void CheckMathTarget(BytecodeModule module, int ordinal, string owner, string selector)
    {
        if (ordinal == -1) return;
        if (ordinal < 0 || ordinal >= module.Functions.Length)
            throw new BytecodeVerificationException("Invalid Math hook target ordinal");
        var function = module.Functions[ordinal];
        string terminal = $"{owner}::{selector}";
        // Linking applies the ordinary private clone prefix. This is a structural
        // check, not lookup by name or proof that arbitrary inputs came from source.
        bool named = function.Name == terminal ||
            function.Name.StartsWith("$module_", StringComparison.Ordinal) &&
            function.Name.EndsWith("_" + terminal, StringComparison.Ordinal) &&
            function.Name.Length > "$module__".Length + terminal.Length;
        if (!named || function.IsAsync || function.IsGenerator || function.ParameterCount < 1 ||
            function.LocalCount < function.ParameterCount || function.RestParameterIndex == 0 ||
            function.Instructions.Length == 0)
            Fail(function, "invalid ordinary managed Math hook target");
    }

    public static void VerifyFunction(BytecodeFunction function)
    {
        bool unused = false;
        VerifyFunctionCore(function, collectObjectKeys: false, ref unused);
    }

    private static void VerifyFunctionCore(BytecodeFunction function, bool collectObjectKeys, ref bool objectKeys)
    {
        ArgumentNullException.ThrowIfNull(function);
        if (function.Name == BytecodeModule.NativePromiseResolveCallOperand)
            Fail(function, "native Promise resolve operand is not a function name");
        var code = function.Instructions;
        var boundaries = new HashSet<int> { 0 };
        var branches = new List<int>();
        bool structured = code.Length > 0 && code[0] == Opcodes.GStart;
        bool needsScopedStackCheck = false;
        int ip = 0;

        while (ip < code.Length)
        {
            int instructionOffset = ip;
            byte opcode = code[ip++];
            if (!OpcodeFormats.TryGet(opcode, out var format))
                Fail(function, $"Unknown opcode 0x{opcode:X2} at {instructionOffset}");
            if (code.Length - ip < format.OperandBytes)
                Fail(function, $"truncated operand at {instructionOffset}");

            if (opcode == Opcodes.GStart && (instructionOffset != 0 || !function.IsGenerator || function.IsAsync))
                Fail(function, "GStart requires a synchronous generator at offset zero");
            if (opcode is >= Opcodes.GBlock and <= Opcodes.GEndFinally && !structured)
                Fail(function, "generator region instruction without GStart");
            needsScopedStackCheck |= opcode == Opcodes.GCallMember ||
                IsComputedRestOpcode(opcode) || IsTemplateOpcode(opcode) || IsOrdinaryIndexOpcode(opcode) ||
                IsOwnDeleteOpcode(opcode) || IsDeclaredClassOpcode(opcode) || opcode == Opcodes.InstanceOfClass || opcode == Opcodes.CheckReceiver || opcode == Opcodes.IterOp ||
                opcode is Opcodes.HasOrdinaryIn or Opcodes.AddOrdinaryPlus or Opcodes.DynBinary or Opcodes.DynUnary;
            ValidateOperands(function, opcode, code, ip, branches);
            if (opcode is Opcodes.Call or Opcodes.NewObject)
                needsScopedStackCheck |= function.StringConstants[ReadInt32(code, ip)] is
                    TextEncoderOperand.Construct or TextEncoderOperand.Encode;
            if (collectObjectKeys && !objectKeys && opcode is (Opcodes.Call or Opcodes.LoadFunc))
                objectKeys = Interpreter.NativeObjectKeys.IsName(function.StringConstants[ReadInt32(code, ip)]);
            ip += format.OperandBytes;
            boundaries.Add(ip);
        }

        foreach (var target in branches)
        {
            if (!boundaries.Contains(target))
                Fail(function, $"branch target {target} is not an instruction boundary");
        }
        if (structured)
            VerifyStructuredGenerator(function);
        else if (needsScopedStackCheck)
            VerifyScopedInstructionStack(function);
    }

    // Called only after full verification; step by actual instruction width,
    // never look for magic bytes inside an operand.
    internal static (bool Generator, bool ComputedRest, bool StringBox, bool Template) GetExtensions(BytecodeModule module)
    {
        bool generator = false;
        bool computedRest = false;
        bool stringBox = false;
        bool template = false;
        foreach (var function in module.Functions)
        {
            var code = function.Instructions;
            for (int offset = 0; offset < code.Length; offset += OpcodeFormats.InstructionSize(code[offset]))
            {
                byte op = code[offset];
                generator |= op is >= Opcodes.GStart and <= Opcodes.GCallMember;
                computedRest |= IsComputedRestOpcode(op);
                template |= IsTemplateOpcode(op);
                if (!stringBox && op == Opcodes.Call)
                    stringBox = IsStringBoxOperand(function.StringConstants[ReadInt32(code, offset + 1)]);
            }
        }
        return (generator, computedRest, stringBox, template);
    }

    internal static bool IsTaggedReferenceOpcode(byte opcode) =>
        opcode is Opcodes.ResolveTemplateReference or Opcodes.CallTemplateReference;

    internal static bool HasTaggedReferenceExtension(BytecodeModule module)
    {
        foreach (var function in module.Functions)
            for (int at = 0; at < function.Instructions.Length; at += OpcodeFormats.InstructionSize(function.Instructions[at]))
                if (IsTaggedReferenceOpcode(function.Instructions[at])) return true;
        return false;
    }

    private static bool IsOrdinaryIndexOpcode(byte opcode) =>
        opcode is Opcodes.LoadOrdinaryIndex or Opcodes.StoreOrdinaryIndex;

    // Called only on verified instruction streams.
    internal static bool HasOrdinaryIndexExtension(BytecodeModule module)
    {
        foreach (var function in module.Functions)
            for (int at = 0; at < function.Instructions.Length; at += OpcodeFormats.InstructionSize(function.Instructions[at]))
                if (IsOrdinaryIndexOpcode(function.Instructions[at])) return true;
        return false;
    }

    private static bool IsOwnDeleteOpcode(byte opcode) =>
        opcode is Opcodes.DeleteOwnField or Opcodes.DeleteOwnIndex;

    // Called only on verified instruction streams.
    internal static bool HasOwnDeleteExtension(BytecodeModule module)
    {
        foreach (var function in module.Functions)
            for (int at = 0; at < function.Instructions.Length; at += OpcodeFormats.InstructionSize(function.Instructions[at]))
                if (IsOwnDeleteOpcode(function.Instructions[at])) return true;
        return false;
    }

    // Called only on verified instruction streams.
    internal static bool HasOrdinaryInExtension(BytecodeModule module)
    {
        foreach (var function in module.Functions)
            for (int at = 0; at < function.Instructions.Length; at += OpcodeFormats.InstructionSize(function.Instructions[at]))
                if (function.Instructions[at] == Opcodes.HasOrdinaryIn) return true;
        return false;
    }

    // Called only on verified instruction streams.
    internal static bool HasDynNumericExtension(BytecodeModule module)
    {
        foreach (var function in module.Functions)
            for (int at = 0; at < function.Instructions.Length; at += OpcodeFormats.InstructionSize(function.Instructions[at]))
                if (function.Instructions[at] is Opcodes.DynBinary or Opcodes.DynUnary) return true;
        return false;
    }

    // v22 (RT-58): any Call to Tdz::<uninit> or Tdz::<check>. Width-identical to every other Call, no extra section.
    // Called only on verified instruction streams.
    internal static bool HasTdzExtension(BytecodeModule module)
    {
        foreach (var function in module.Functions)
        {
            var code = function.Instructions;
            for (int at = 0; at < code.Length; at += OpcodeFormats.InstructionSize(code[at]))
                if (code[at] == Opcodes.Call &&
                    function.StringConstants[ReadInt32(code, at + 1)] is TdzOperand.Uninit or TdzOperand.Check) return true;
        }
        return false;
    }

    // v23 (RT-52): any IterOp instruction (lazy for...of). Width-identical, no extra section.
    internal static bool HasIterExtension(BytecodeModule module)
    {
        foreach (var function in module.Functions)
            for (int at = 0; at < function.Instructions.Length; at += OpcodeFormats.InstructionSize(function.Instructions[at]))
                if (function.Instructions[at] == Opcodes.IterOp) return true;
        return false;
    }

    // v21 (RT-55 stage 3b): any CheckReceiver instruction. Width-identical to InstanceOfClass, no extra section.
    internal static bool HasNullishReceiverExtension(BytecodeModule module)
    {
        foreach (var function in module.Functions)
            for (int at = 0; at < function.Instructions.Length; at += OpcodeFormats.InstructionSize(function.Instructions[at]))
                if (function.Instructions[at] == Opcodes.CheckReceiver) return true;
        return false;
    }

    // v20: a class lineage table, or any InstanceOfClass instruction (which needs one to be readable).
    internal static bool HasClassLineageExtension(BytecodeModule module)
    {
        if (module.ClassLineage != null) return true;
        foreach (var function in module.Functions)
            for (int at = 0; at < function.Instructions.Length; at += OpcodeFormats.InstructionSize(function.Instructions[at]))
                if (function.Instructions[at] == Opcodes.InstanceOfClass) return true;
        return false;
    }

    internal static bool HasOrdinaryPlusExtension(BytecodeModule module)
    {
        foreach (var function in module.Functions)
            for (int at = 0; at < function.Instructions.Length; at += OpcodeFormats.InstructionSize(function.Instructions[at]))
                if (function.Instructions[at] == Opcodes.AddOrdinaryPlus) return true;
        return false;
    }

    private static bool IsTemplateOpcode(byte opcode) =>
        opcode is >= Opcodes.LoadTemplateObject and <= Opcodes.CallTemplateReference;

    private static bool IsStringBoxOperand(string s) => s is StringValueOperand.IsBox or StringValueOperand.ConstructBox;

    private static bool IsPrivateDateOperand(string s) => s == DateMemberOperand.Construct || DateMemberOperand.Arity(s) != 0 || DateMemberOperand.LateSelector(s) != null;

    private static bool IsComputedRestOpcode(byte op) =>
        op is >= Opcodes.NormalizeObjectRestKey and <= Opcodes.ObjectRestComputed;

    private static void ValidateOperands(BytecodeFunction function, byte opcode, byte[] code, int offset,
        List<int> branches)
    {
        // Only executable target roles are reserved; this spelling remains a
        // valid ordinary string or property key.
        if (opcode is Opcodes.Call or Opcodes.CallHost or Opcodes.CallVirt or
            Opcodes.NewObject or Opcodes.LoadFunc or Opcodes.MakeClosure or
            Opcodes.CallTemplateMethod or Opcodes.CheckTemplateReceiver or
            Opcodes.LoadGlobal or Opcodes.StoreGlobal or Opcodes.TypeCheck)
        {
            int index = ReadInt32(code, offset);
            if ((uint)index < (uint)function.StringConstants.Length &&
                function.StringConstants[index] == BytecodeModule.NativePromiseResolveCallOperand &&
                (opcode != Opcodes.Call || ReadInt32(code, offset + 4) is not (0 or 1)))
                Fail(function, "native Promise resolve operand requires CALL with zero or one argument");
            // RT-97 constants are never an executable target, also under a linked module prefix. The
            // exceptions are a `super` operand and a bodyless method operand as the target of a CALL
            // that passes a receiver.
            if ((uint)index < (uint)function.StringConstants.Length &&
                function.StringConstants[index].Contains(MethodOperand.Prefix, StringComparison.Ordinal) &&
                !(opcode == Opcodes.Call &&
                    (MethodOperand.TryParseSuper(function.StringConstants[index], out _, out bool spread, out _, out _)
                        ? (spread ? ReadInt32(code, offset + 4) == 2 : ReadInt32(code, offset + 4) >= 1)
                        : MethodOperand.TryParseSpreadSuper(function.StringConstants[index], out _) ||
                            MethodOperand.TryParseMethodValue(function.StringConstants[index], out _)
                            ? ReadInt32(code, offset + 4) == 2
                            : MethodOperand.TryParseInterfaceRead(function.StringConstants[index], out _)
                            ? ReadInt32(code, offset + 4) == 1
                            : MethodOperand.IsApply(function.StringConstants[index])
                            ? (function.StringConstants[index] == MethodOperand.ApplySpread
                                ? ReadInt32(code, offset + 4) == 3 : ReadInt32(code, offset + 4) >= 2)
                            : MethodOperand.TryParseVirtual(function.StringConstants[index], out _) &&
                                ReadInt32(code, offset + 4) >= 1)))
                Fail(function, "reserved member call constant used as a target");
        }

        switch (opcode)
        {
            case Opcodes.IterOp:
                if (ReadInt32(code, offset) is < 0 or > 3) Fail(function, "invalid iteration operation");
                break;
            case Opcodes.DynBinary:
                if (code[offset] > (byte)DynBinaryKind.StepSub) Fail(function, $"invalid dynamic binary kind at {offset}");
                break;
            case Opcodes.DynUnary:
                if (code[offset] > (byte)DynUnaryKind.ToInt32) Fail(function, $"invalid dynamic unary kind at {offset}");
                break;
            case Opcodes.AddOrdinaryPlus:
                if ((OrdinaryPlusFallback)code[offset] is not
                    (OrdinaryPlusFallback.Int64 or OrdinaryPlusFallback.Float64 or OrdinaryPlusFallback.Concat))
                    Fail(function, $"invalid ordinary plus fallback at {offset}");
                break;
            case Opcodes.LoadLocal:
            case Opcodes.StoreLocal:
            {
                int first = ReadInt32(code, offset);
                if (first < 0 || first >= function.LocalCount + function.ParameterCount) Fail(function, $"local index {first} is out of range");
                break;
            }
            case Opcodes.LoadArg:
            {
                int first = ReadInt32(code, offset);
                if (first < 0 || first >= function.ParameterCount) Fail(function, $"argument index {first} is out of range");
                break;
            }
            case Opcodes.LoadTemplateText:
            case Opcodes.LoadTemplateObject:
            {
                int index = ReadInt32(code, offset);
                if ((uint)index >= (uint)function.StringConstants.Length ||
                    !TemplateDescriptor.TryInspect(function.StringConstants[index], out var shape) ||
                    opcode == Opcodes.LoadTemplateText && (shape.Slots != 1 ||
                        !function.StringConstants[index].AsSpan(8, 9).SequenceEqual("000000001")))
                    Fail(function, "invalid template object descriptor");
                break;
            }
            case Opcodes.CallTemplateMethod:
            case Opcodes.CheckTemplateReceiver:
            {
                int selector = ReadInt32(code, offset);
                if (opcode == Opcodes.CheckTemplateReceiver && selector == -1) break;
                if ((uint)selector >= (uint)function.StringConstants.Length ||
                    !function.StringConstants[selector].Contains("::", StringComparison.Ordinal) ||
                    function.StringConstants[selector].EndsWith("::.ctor", StringComparison.Ordinal) ||
                    IsPrivateDateOperand(function.StringConstants[selector]) ||
                    function.StringConstants[selector] is (TextEncoderOperand.Construct or TextEncoderOperand.Encode))
                    Fail(function, "invalid declared template method target");
                if (opcode == Opcodes.CallTemplateMethod &&
                    ReadInt32(code, offset + 4) is < 2 or > (TemplateDescriptor.MaxSlots + 1))
                    Fail(function, "invalid declared template method argument count");
                break;
            }
            case Opcodes.NewDeclaredClass:
                if (ReadInt32(code, offset + 4) < 0)
                    Fail(function, "negative declared construction argument count");
                break;
            case Opcodes.InvokeTypedDotTag:
                if (ReadInt32(code, offset) is < 1 or > TemplateDescriptor.MaxSlots)
                    Fail(function, "invalid typed dot tag argument count");
                break;
            case Opcodes.ResolveTemplateReference:
                if (ReadInt32(code, offset) is not (0 or 1))
                    Fail(function, "invalid tagged reference kind");
                break;
            case Opcodes.CallTemplateReference:
            case Opcodes.CallTemplateValue:
                if (ReadInt32(code, offset) is < 1 or > TemplateDescriptor.MaxSlots)
                    Fail(function, "invalid tagged argument count");
                break;
            case Opcodes.LoadConstString:
            case Opcodes.LoadConstBigInt:
            case Opcodes.LoadField:
            case Opcodes.HasFieldLiteral:
            case Opcodes.InstanceOfClass:
            case Opcodes.CheckReceiver:
            case Opcodes.StoreField:
            case Opcodes.Call:
            case Opcodes.CallHost:
            case Opcodes.CallVirt:
            case Opcodes.NewObject:
            case Opcodes.LoadFunc:
            case Opcodes.MakeClosure:
            {
                int first = ReadInt32(code, offset);
                if (first < 0 || first >= function.StringConstants.Length) Fail(function, $"string index {first} is out of range");
                if (IsStringBoxOperand(function.StringConstants[first]) &&
                    opcode is (Opcodes.Call or Opcodes.CallHost or Opcodes.CallVirt or Opcodes.NewObject or Opcodes.LoadFunc or Opcodes.MakeClosure) &&
                    (opcode != Opcodes.Call ||
                        ReadInt32(code, offset + 4) != (function.StringConstants[first] == StringValueOperand.IsBox ? 1 : 2)))
                    Fail(function, "native String box operand requires a fixed-arity CALL");
                if (function.StringConstants[first] == DateMemberOperand.Construct &&
                    opcode is (Opcodes.Call or Opcodes.CallHost or Opcodes.CallVirt or Opcodes.LoadFunc or Opcodes.MakeClosure))
                    Fail(function, "native Date allocation operand requires NEW_OBJECT");
                if (DateMemberOperand.LateSelector(function.StringConstants[first]) != null &&
                    opcode is (Opcodes.Call or Opcodes.CallHost or Opcodes.CallVirt or Opcodes.NewObject or Opcodes.LoadFunc or Opcodes.MakeClosure) &&
                    (opcode != Opcodes.CallVirt || ReadInt32(code, offset + 4) < 1))
                    Fail(function, "native Date late reader operand requires receiver-bearing CALL_VIRT");
                if (function.StringConstants[first] is TdzOperand.Uninit or TdzOperand.Check &&
                    opcode is (Opcodes.Call or Opcodes.CallHost or Opcodes.CallVirt or Opcodes.NewObject or Opcodes.LoadFunc or Opcodes.MakeClosure) &&
                    (opcode != Opcodes.Call || ReadInt32(code, offset + 4) != (function.StringConstants[first] == TdzOperand.Uninit ? 1 : 2)))
                    Fail(function, "Tdz operand requires a fixed-arity CALL");
                int dateArity = DateMemberOperand.Arity(function.StringConstants[first]);
                if (dateArity != 0 &&
                    opcode is (Opcodes.Call or Opcodes.CallHost or Opcodes.CallVirt or Opcodes.NewObject or Opcodes.LoadFunc or Opcodes.MakeClosure) &&
                    (opcode != Opcodes.Call || ReadInt32(code, offset + 4) != dateArity))
                    Fail(function, "native Date member operand requires a fixed-arity CALL");
                if (opcode is (Opcodes.Call or Opcodes.CallHost or Opcodes.CallVirt or Opcodes.NewObject or Opcodes.MakeClosure)
                    && function.StringConstants[first] == BytecodeModule.NativeBigIntValueOperand)
                    Fail(function, "native BigInt value operand requires LOAD_FUNC");
                if (opcode is (Opcodes.CallHost or Opcodes.CallVirt or Opcodes.NewObject or Opcodes.LoadFunc or Opcodes.MakeClosure)
                    && function.StringConstants[first] == BytecodeModule.NativeBigIntCallOperand)
                    Fail(function, "native BigInt call operand requires CALL");
                int bigIntArity = BigIntValueOperand.Arity(function.StringConstants[first]);
                if (bigIntArity != 0 &&
                    opcode is (Opcodes.Call or Opcodes.CallHost or Opcodes.CallVirt or Opcodes.NewObject or Opcodes.LoadFunc or Opcodes.MakeClosure) &&
                    (opcode != Opcodes.Call || ReadInt32(code, offset + 4) != bigIntArity))
                    Fail(function, "native BigInt member operand requires a fixed-arity CALL");
                if (opcode is (Opcodes.Call or Opcodes.CallHost or Opcodes.CallVirt or Opcodes.NewObject or Opcodes.MakeClosure)
                    && function.StringConstants[first] == BytecodeModule.NativeStringValueOperand)
                    Fail(function, "native String value operand requires LOAD_FUNC");
                if (opcode is (Opcodes.Call or Opcodes.CallHost or Opcodes.CallVirt or Opcodes.NewObject or Opcodes.MakeClosure)
                    && BytecodeModule.IsNativeDateStaticOperand(function.StringConstants[first]))
                    Fail(function, "native Date static value operand requires LOAD_FUNC");
                if (function.StringConstants[first] == BytecodeModule.StringObjectLiteralOperand &&
                    opcode is Opcodes.Call or Opcodes.CallHost or Opcodes.CallVirt or Opcodes.LoadFunc or Opcodes.MakeClosure or Opcodes.NewObject &&
                    (opcode != Opcodes.NewObject || ReadInt32(code, offset + 4) != 0))
                    Fail(function, "ordinary object literal operand requires zero-arity NEW_OBJECT");
                if (opcode is Opcodes.Call or Opcodes.CallHost or Opcodes.CallVirt or Opcodes.NewObject && ReadInt32(code, offset + 4) < 0)
                    Fail(function, "negative argument count");
                if (opcode is Opcodes.Call or Opcodes.CallHost or Opcodes.CallVirt or
                    Opcodes.NewObject or Opcodes.LoadFunc or Opcodes.MakeClosure)
                {
                    var operand = function.StringConstants[first];
                    if (operand == TextEncoderOperand.Construct &&
                        (opcode != Opcodes.NewObject || ReadInt32(code, offset + 4) != 0))
                        Fail(function, "native TextEncoder allocation requires zero-arity NEW_OBJECT");
                    if (operand == TextEncoderOperand.Encode &&
                        (opcode != Opcodes.Call || ReadInt32(code, offset + 4) is not (1 or 2)))
                        Fail(function, "native TextEncoder encode requires receiver-bearing CALL");
                }
                break;
            }
            case Opcodes.LoadConstDecimal:
            {
                int first = ReadInt32(code, offset);
                if (first < 0 || first >= function.DecimalConstants.Length) Fail(function, $"decimal index {first} is out of range");
                break;
            }
            case Opcodes.ObjectRestComputed:
                if (ReadInt32(code, offset) < 0) Fail(function, "negative computed object rest exclusion count");
                break;
            case Opcodes.NewArray:
            {
                int first = ReadInt32(code, offset);
                if (first < 0) Fail(function, "negative array capacity");
                break;
            }
            case Opcodes.Branch:
            case Opcodes.BranchTrue:
            case Opcodes.BranchFalse:
            case Opcodes.EnterTry:
            {
                int first = ReadInt32(code, offset);
                if (first < 0 || first > function.Instructions.Length) Fail(function, $"branch target {first} is out of range");
                branches.Add(first);
                break;
            }
            case Opcodes.LoadConstBool:
                if (code[offset] > 1) Fail(function, "boolean literal must be 0 or 1");
                break;
            case Opcodes.DeleteOwnField:
            case Opcodes.DeleteField:
            {
                int first = ReadInt32(code, offset);
                if (first < 0 || first >= function.StringConstants.Length) Fail(function, $"string index {first} is out of range");
                break;
            }
        }
    }

    private static int ReadInt32(byte[] code, int offset) => BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(offset, 4));

    private static void Fail(BytecodeFunction function, string message) =>
        throw new BytecodeVerificationException($"Bytecode verification failed for '{function.Name}': {message}");
}
