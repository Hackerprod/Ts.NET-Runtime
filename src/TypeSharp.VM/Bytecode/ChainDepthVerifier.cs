namespace TypeSharp.VM.Bytecode;

// Optional chains jump from several guards to one shared exit block: every guard and the
// normal path must reach it with the same operand stack depth. This walks a compiled
// function that contains a chain and fails on any inconsistent stack join (or an
// instruction that underflows the stack). Functions using an opcode without a stack
// contract cannot be checked and are counted as skipped. On in Debug builds; tests
// switch it on explicitly so Release runs fail loudly too.
public static class ChainDepthVerifier
{
#if DEBUG
    public static bool Enabled { get; set; } = true;
#else
    public static bool Enabled { get; set; }
#endif
    private static int _verified;
    private static int _skipped;
    public static int VerifiedFunctions => Volatile.Read(ref _verified);
    public static int SkippedFunctions => Volatile.Read(ref _skipped);

    internal static void Verify(BytecodeFunction function)
    {
        if (!Enabled) return;
        if (BytecodeVerifier.TryVerifyStackJoins(function))
            Interlocked.Increment(ref _verified);
        else
            Interlocked.Increment(ref _skipped);
    }
}

public static partial class BytecodeVerifier
{
    // False when the function cannot be checked (structured generator, or an opcode without a stack contract).
    internal static bool TryVerifyStackJoins(BytecodeFunction function)
    {
        var code = function.Instructions;
        if (code.Length > 0 && code[0] == Opcodes.GStart) return false;
        var decoded = DecodeGeneratorInstructions(function).ToDictionary(i => i.Offset);
        var depths = new Dictionary<int, int>();
        var work = new Queue<int>();
        Enqueue(0, 0);
        while (work.TryDequeue(out int offset))
        {
            var ins = decoded[offset];
            var (required, delta) = StackEffectOrUnknown(function, ins);
            if (required == UnknownStackContract) return false;
            int depth = depths[offset];
            if (required < 0 || depth < required)
                Fail(function, $"chain stack check: insufficient operands at {offset}");
            depth += delta;
            if (ins.Op is Opcodes.Return or Opcodes.ReturnVoid or Opcodes.Throw)
                continue;
            if (ins.Op == Opcodes.EnterTry)
                Enqueue(ins.A, depth + 1);
            if (ins.Op is Opcodes.Branch or Opcodes.BranchTrue or Opcodes.BranchFalse)
                Enqueue(ins.A, depth);
            if (ins.Op != Opcodes.Branch)
                Enqueue(ins.Next, depth);
        }
        return true;

        void Enqueue(int offset, int depth)
        {
            if (offset == code.Length) return;
            if (depths.TryAdd(offset, depth))
                work.Enqueue(offset);
            else if (depths[offset] != depth)
                Fail(function, $"chain stack check: incompatible stack join at {offset} ({depths[offset]} vs {depth})");
        }
    }
}
