using TextEncoderOperand = TypeSharp.IR.TextEncoderOperand;
using OrdinaryPlusFallback = TypeSharp.IR.OrdinaryPlusFallback;
using DateMemberOperand = TypeSharp.IR.DateMemberOperand;
using MethodOperand = TypeSharp.IR.MethodOperand;
using System.Collections.Concurrent;
using TypeSharp.Syntax;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using TemplateDescriptor = TypeSharp.IR.TemplateDescriptor;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

public sealed class VMRuntimeLimits
{
    /// <summary>The value of <see cref="MaximumInstructions"/> and <see cref="MaximumMemoryBytes"/> that sets no limit.</summary>
    public const long Unlimited = long.MaxValue;

    /// <summary>Time one execution may take, 30 seconds by default; <see cref="Timeout.InfiniteTimeSpan"/> disables it.</summary>
    public TimeSpan ExecutionTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Instructions one execution may run. <see cref="Unlimited"/> by default.</summary>
    public long MaximumInstructions { get; set; } = Unlimited;

    /// <summary>
    /// Approximate safety net on what one execution allocates, cumulative and not a limit on live or process memory.
    /// <see cref="Unlimited"/> by default.
    /// </summary>
    public long MaximumMemoryBytes { get; set; } = Unlimited;

    private int _maximumRecursionDepth = DefaultMaximumRecursionDepth;
    private int _maximumNativeReentryDepth = DefaultMaximumNativeReentryDepth;

    /// <summary>Default of <see cref="MaximumRecursionDepth"/>.</summary>
    public const int DefaultMaximumRecursionDepth = 10_000;

    /// <summary>Default of <see cref="MaximumNativeReentryDepth"/>.</summary>
    public const int DefaultMaximumNativeReentryDepth = 1024;

    /// <summary>
    /// Maximum number of script call frames alive at once in one execution (the call-stack size). Exceeding it throws
    /// a catchable script <c>RangeError: Maximum call stack size exceeded</c>. Plain script-to-script calls cost heap
    /// only (about 2.5 KB per frame, charged against <see cref="MaximumMemoryBytes"/> when a quota is set), so the default is deep
    /// enough for legitimate recursion on any host thread. Read on every call, so changing it on a live limits
    /// object applies to the next call. Values below 1 throw <see cref="ArgumentOutOfRangeException"/>.
    /// </summary>
    public int MaximumRecursionDepth
    {
        get => _maximumRecursionDepth;
        set => _maximumRecursionDepth = RequirePositive(value);
    }

    /// <summary>
    /// Maximum number of script frames nested on the host (C#) stack at once: frames entered re-entrantly from
    /// native code (Array callbacks, getters and setters, constructors, generator resumption, closures called
    /// through natives) rather than by a plain script-to-script call. Exceeding it throws the same
    /// <c>RangeError</c>. Each such level costs a large C# frame, so the depth that fits also depends on the
    /// thread's stack size: whenever the real remaining stack is short the same <c>RangeError</c> is raised first,
    /// so a small host thread never overflows. Values below 1 throw <see cref="ArgumentOutOfRangeException"/>.
    /// </summary>
    public int MaximumNativeReentryDepth
    {
        get => _maximumNativeReentryDepth;
        set => _maximumNativeReentryDepth = RequirePositive(value);
    }

    /// <summary>Obsolete name of <see cref="MaximumNativeReentryDepth"/>. It no longer caps plain script-to-script calls; use <see cref="MaximumRecursionDepth"/> for the total.</summary>
    [Obsolete("Use MaximumNativeReentryDepth (frames nested on the host stack) or MaximumRecursionDepth (total frames).")]
    public int HostStackSafetyFrameLimit
    {
        get => MaximumNativeReentryDepth;
        set => MaximumNativeReentryDepth = value;
    }

    private static int RequirePositive(int value) =>
        value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The limit must be at least 1.");
}

/// <summary>
/// Behavioural switches of an <see cref="Interpreter"/>. The interpreter copies the values when it is constructed,
/// so changing this object afterwards never affects an interpreter that already exists.
/// </summary>
public sealed class VMRuntimeOptions
{
    /// <summary>
    /// RT-55 stage 3. ON by default (JavaScript semantics): reading a member or element of <c>null</c> or
    /// <c>undefined</c> (<c>x.y</c>, <c>x[k]</c>, destructuring a nullish source, and calls or getters on a nullish
    /// typed receiver) throws a catchable <c>TypeError</c>. OFF keeps the lenient reads of earlier versions
    /// (<c>undefined.y</c> yields <c>null</c>). Stores, calls through <c>null</c> and <c>delete</c> throw in both modes.
    /// </summary>
    public bool ThrowOnNullishMemberRead { get; set; } = true;
}

public sealed class ExecutionContext : IDisposable
{
    internal bool ThrowOnNullishRead { get; }
    private readonly CancellationTokenSource _cts;
    private bool _disposed;

    internal object MathIdentity { get; } = new();
    // Only an active Execute scope publishes a verified, capability-bearing image.
    // Resume paths may execute a different defining module; they cannot borrow this.
    internal BytecodeModule? ObjectKeysImage { get; set; }
    internal bool CanSelectObjectKeys(BytecodeModule module) =>
        !_disposed && ReferenceEquals(module, ObjectKeysImage);
    internal object TypedDotContextIdentity { get; } = new();
    internal object TextEncoderIdentity => TypedDotContextIdentity;
    // Synchronous, nested native String operations in this execution own
    // separate deltas in this one in-flight scratch ledger.
    internal long PendingNativeStringBytes { get; set; }
    internal long PendingBigIntBytes { get; set; }
    internal long PendingUint8ArrayBytes { get; set; }
    private ConditionalWeakTable<TsFunctionValue, object>? _numberReferences;

    internal void RememberNumberReference(TsFunctionValue value, object image)
    {
        if (!_disposed)
            (_numberReferences ??= new()).Add(value, image);
    }

    internal bool IsNumberReference(TsFunctionValue value, object image) =>
        !_disposed && _numberReferences != null && _numberReferences.TryGetValue(value, out var token) &&
        ReferenceEquals(token, image);
    internal bool IsDisposed => _disposed;

    // RT-97: the one value of each method read in an image, so that reading it again allocates nothing.
    private ConditionalWeakTable<BytecodeModule, TsFunctionValue?[]>? _methodValues;
    private Tuple<BytecodeModule, TsFunctionValue?[]>? _lastMethodValues;

    internal TsFunctionValue?[] MethodValues(BytecodeModule module)
    {
        var last = _lastMethodValues;
        if (last != null && ReferenceEquals(last.Item1, module))
            return last.Item2;
        var table = LazyInitializer.EnsureInitialized(ref _methodValues)
            .GetValue(module, static image => new TsFunctionValue?[image.Functions.Length]);
        _lastMethodValues = Tuple.Create(module, table);
        return table;
    }

    public long InstructionCount { get; set; }
    public Stack<CallFrame> CallStack { get; } = new();
    public CancellationToken CancellationToken => _cts.Token;
    public TsHeap Heap { get; }
    public VMRuntimeLimits Limits { get; }
    public IDictionary<string, TsValue> Globals { get; }
    public HashSet<string> InitializedModules { get; } = new(StringComparer.Ordinal);

    // RT-114: the initializer that failed in this context, and why.
    internal (string Initializer, Exception Cause)? FailedInitialization { get; private set; }

    // Exception-filter side effect: records the failure without catching and rethrowing it.
    internal bool RecordFailedInitialization(string initializer, Exception cause)
    {
        FailedInitialization ??= (initializer, cause);
        return false;
    }

    public ExecutionContext(VMRuntimeLimits limits, TsHeap heap, IDictionary<string, TsValue>? globals = null, VMRuntimeOptions? options = null)
        : this(limits, heap, globals, (options ?? new VMRuntimeOptions()).ThrowOnNullishMemberRead)
    {
    }

    /// <summary>
    /// A context the host can cancel through <paramref name="cancellationToken"/>, in addition to
    /// <see cref="VMRuntimeLimits.ExecutionTimeout"/>. Dispose it: until then it stays registered on the token.
    /// </summary>
    public ExecutionContext(VMRuntimeLimits limits, TsHeap heap, IDictionary<string, TsValue>? globals,
        VMRuntimeOptions? options, CancellationToken cancellationToken)
        : this(limits, heap, globals, (options ?? new VMRuntimeOptions()).ThrowOnNullishMemberRead, cancellationToken)
    {
    }

    internal ExecutionContext(VMRuntimeLimits limits, TsHeap heap, IDictionary<string, TsValue>? globals, bool throwOnNullishRead,
        CancellationToken cancellationToken = default)
    {
        ThrowOnNullishRead = throwOnNullishRead;
        Limits = limits;
        Heap = heap;
        Globals = globals ?? new Dictionary<string, TsValue>(StringComparer.Ordinal);
        _cts = Deadline(limits.ExecutionTimeout, cancellationToken);
    }

    private static CancellationTokenSource Deadline(TimeSpan timeout, CancellationToken host)
    {
        if (!host.CanBeCanceled)
            return new CancellationTokenSource(timeout);
        var linked = CancellationTokenSource.CreateLinkedTokenSource(host);
        if (timeout == TimeSpan.Zero) linked.Cancel(); // already expired, as without a host token
        else if (timeout != Timeout.InfiniteTimeSpan) linked.CancelAfter(timeout);
        return linked;
    }

    public void IncrementInstruction()
    {
        InstructionCount++;
        if (InstructionCount > Limits.MaximumInstructions)
            throw new InvalidOperationException("Execution limit exceeded");
    }

    public void CheckRecursionDepth()
    {
        if (CallStack.Count > EffectiveMaximumCallFrames())
            throw Builtins.ScriptRangeError(Interpreter.CallStackExceededMessage);
    }

    // Frames currently entered through a C# call (not an inline script-to-script call).
    internal int HostActivations;

    public int EffectiveMaximumCallFrames() => Limits.MaximumRecursionDepth;

    public void CheckMemory()
    {
        if (Heap.LogicalBytes > Math.Min(Heap.MaxBytes, Limits.MaximumMemoryBytes))
        {
            var frame = CallStack.Count > 0 ? CallStack.Peek() : null;
            var frameDetail = frame == null
                ? "frame=<none>"
                : $"frame={frame.Function.Name}, ip={frame.InstructionPointer}, codeBytes={frame.Function.Instructions.Length}, strings={frame.Function.StringConstants.Length}";
            throw new InvalidOperationException(
                $"Memory limit exceeded: logicalBytes={Heap.LogicalBytes}, maxBytes={Heap.MaxBytes}, " +
                $"objects={Heap.ObjectsCreated}, arrays={Heap.ArraysCreated}, maps={Heap.MapsCreated}, " +
                $"instructions={InstructionCount}, {frameDetail}");
        }
    }

    public void CheckCancellation()
    {
        CancellationToken.ThrowIfCancellationRequested();
    }

    // RT-114: for native loops that run no instruction. Only while reading or building, never while
    // writing a value the script holds back in place.
    internal static void Poll(int index)
    {
        if ((index & 1023) == 0) _running?.CheckCancellation();
    }

    // RT-85: conversions with no context of their own still answer to the script running on this thread.
    [ThreadStatic] private static ExecutionContext? _running;

    internal static ExecutionContext? Running
    {
        get => _running;
        set => _running = value;
    }

    // Admits a text of `units` characters built for the running script; the host outside a call is free.
    internal static void AdmitText(long units) => _running?.EnsureAllocatable(checked(2 * units));

    // RT-85: whether `bytes` more fit in the quota, asked before allocating them.
    internal void EnsureAllocatable(long bytes)
    {
        long limit = Math.Min(Heap.MaxBytes, Limits.MaximumMemoryBytes);
        long used = Heap.LogicalBytes;
        long pending = checked(PendingNativeStringBytes + PendingBigIntBytes + PendingUint8ArrayBytes);
        if (used > limit || pending > limit - used || bytes > limit - used - pending)
            throw new InvalidOperationException("Memory limit exceeded while materializing values");
    }

    internal long TextAllowance() => Math.Max(0, Math.Min(Heap.MaxBytes, Limits.MaximumMemoryBytes) - Heap.LogicalBytes -
        PendingNativeStringBytes - PendingBigIntBytes - PendingUint8ArrayBytes) / 2;

    internal void Charge(long bytes)
    {
        EnsureAllocatable(bytes);
        Heap.AccountNativeBytes(bytes);
    }

    // Instructions for the elements a native loop is about to visit.
    internal void Debit(long work)
    {
        CheckCancellation();
        if (InstructionCount > Limits.MaximumInstructions || work > Limits.MaximumInstructions - InstructionCount)
            throw new InvalidOperationException("Execution limit exceeded");
        InstructionCount += work;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Dispose();
    }
}

public sealed class ExecutionLease : IDisposable
{
    private readonly ExecutionContext _context;
    private bool _disposed;

    public ExecutionContext Context => _context;

    public ExecutionLease(ExecutionContext context)
    {
        _context = context;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _context.Dispose();
    }
}

public delegate TsValue? HostFunctionDelegate(string name, TsValue[] args);

internal sealed class TsGeneratorYieldException : Exception
{
    public TsValue Value { get; }

    public TsGeneratorYieldException(TsValue value)
    {
        Value = value;
    }
}

public sealed partial class Interpreter
{
    private readonly TsHeap _heap;
    // A Hosting invocation has a fresh budget/cancellation context but the
    // installed image and module globals remain live in this interpreter.
    private readonly object _taggedRealm = new();
    private readonly VMRuntimeLimits _limits;
    private readonly bool _throwOnNullishRead;
    private readonly Dictionary<string, HostFunctionDelegate> _hostFunctions = new();
    private readonly ExecutionProfile _profile = new();
    private readonly ConditionalWeakTable<BytecodeFunction, ConcurrentDictionary<int, int>> _callInlineCaches = new();

    public TsHeap Heap => _heap;
    public ExecutionProfile Profile => _profile;

    public static IReadOnlySet<string> HigherOrderIntrinsicNames => HigherOrderIntrinsics;
    internal const string PackedArrayConstructorCall = "Array::<ctor-spread>";
    internal const string PackedArrayFromCall = "Array::<from-spread>";
    // `Uint8Array.of` / `Uint8Array.from`. The angle brackets keep them apart from a user class named Uint8Array.
    internal const string Uint8ArrayOfCall = "Uint8Array::<of>";
    internal const string Uint8ArrayFromCall = "Uint8Array::<from>";
    /// <summary>The <see cref="VMRuntimeOptions.ThrowOnNullishMemberRead"/> value this interpreter was built with.</summary>
    public bool ThrowOnNullishMemberRead => _throwOnNullishRead;
    internal IReadOnlyCollection<string> HostFunctionNames => _hostFunctions.Keys;

    public Interpreter(VMRuntimeLimits? limits = null, VMRuntimeOptions? options = null)
    {
        _limits = limits ?? new VMRuntimeLimits();
        // Snapshot: later changes to the caller's options object cannot flip a running interpreter.
        _throwOnNullishRead = (options ?? new VMRuntimeOptions()).ThrowOnNullishMemberRead;
        _heap = new TsHeap(_limits.MaximumMemoryBytes) { LiveLimits = _limits };
    }

    public void RegisterHostFunction(string name, HostFunctionDelegate func)
    {
        _hostFunctions[name] = func;
    }

    public ExecutionContext CreateContext()
    {
        // The logical allocation budget is a per-execution limit, not a
        // lifetime counter — reset the ledger, keep the shared heap so host
        // functions allocating through Interpreter.Heap still count.
        _heap.Reset();
        return new ExecutionContext(_limits, _heap, null, _throwOnNullishRead);
    }

    public ExecutionContext CreateContext(IDictionary<string, TsValue> globals)
    {
        _heap.Reset();
        return new ExecutionContext(_limits, _heap, globals, _throwOnNullishRead);
    }

    /// <summary>A context cancelled by <paramref name="cancellationToken"/> or by the execution timeout. The caller disposes it.</summary>
    public ExecutionContext CreateContext(CancellationToken cancellationToken)
    {
        _heap.Reset();
        return new ExecutionContext(_limits, _heap, null, _throwOnNullishRead, cancellationToken);
    }

    /// <inheritdoc cref="CreateContext(CancellationToken)"/>
    public ExecutionContext CreateContext(IDictionary<string, TsValue> globals, CancellationToken cancellationToken)
    {
        _heap.Reset();
        return new ExecutionContext(_limits, _heap, globals, _throwOnNullishRead, cancellationToken);
    }

    public TsValue? Execute(BytecodeModule module, string entryPoint, TsValue[]? args = null, ExecutionContext? context = null)
    {
        bool selectsObjectKeys = BytecodeVerifier.VerifyAndSelectObjectKeys(module);
        bool ownsContext = context == null;
        var ctx = context ?? CreateContext();
        if (ctx.FailedInitialization is { } failed)
            throw new TypeSharpModuleInitializationException(failed.Initializer, null, failed.Cause);
        bool initializing = false;
        var previousKeysImage = ctx.ObjectKeysImage;
        ctx.ObjectKeysImage = selectsObjectKeys ? module : null;
        ctx.Heap.EnterExecution();
        var previousRunning = ExecutionContext.Running;
        ExecutionContext.Running = ctx;
        try
        {
            if (!module.FunctionIndex.TryGetValue(entryPoint, out int funcIdx))
                throw new InvalidOperationException($"Entry point '{entryPoint}' not found");

            if (entryPoint.StartsWith("$module_init_", StringComparison.Ordinal))
            {
                ctx.CheckCancellation(); // a context cancelled before it starts has not failed
                ctx.InitializedModules.Add(entryPoint);
                initializing = true;
            }
            else
                EnsureModuleInitializers(module, ctx);

            var func = module.Functions[funcIdx];
            _profile.RecordCall(module.Name, func.Name);
            var frame = CreateCallFrame(func, null, args ?? Array.Empty<TsValue>(), ctx);

            if (func.IsGenerator)
                return new TsGeneratorValue(module, frame);

            try
            {
                return ExecuteManagedFrame(func, frame, module, ctx);
            }
            catch (TsThrownException thrown)
            {
                // Uncaught script throw crossing into the host surfaces as a
                // TypeSharpScriptException (an InvalidOperationException with the
                // thrown message and a snapshot of the thrown value).
                throw TypeSharpScriptException.From(thrown);
            }
        }
        catch (Exception failure) when (initializing && ctx.RecordFailedInitialization(entryPoint, failure))
        {
            throw;
        }
        finally
        {
            ExecutionContext.Running = previousRunning;
            ctx.Heap.LeaveExecution();
            ctx.ObjectKeysImage = previousKeysImage;
            if (ownsContext)
                ctx.Dispose();
        }
    }

    private TsValue ExecuteManagedFrame(BytecodeFunction function, CallFrame frame, BytecodeModule module, ExecutionContext ctx)
    {
        PushManagedFrame(ctx, frame);
        try
        {
            return FinishFunctionResult(function, ExecuteFrame(frame, module, ctx));
        }
        finally
        {
            PopManagedFrame(ctx, frame);
        }
    }

    private TsValue? ExecuteManagedFrameRaw(CallFrame frame, BytecodeModule module, ExecutionContext ctx)
    {
        PushManagedFrame(ctx, frame);
        try
        {
            return ExecuteFrame(frame, module, ctx);
        }
        finally
        {
            PopManagedFrame(ctx, frame);
        }
    }

    internal const string CallStackExceededMessage = "Maximum call stack size exceeded";

    // Retained size of one frame (256-slot operand stack, locals, bookkeeping), rounded up. Frames are charged
    // against the memory limit when they are pushed, in steps of FrameMemoryCheckInterval frames.
    private const long FrameCostBytes = 2560;
    private const int FrameMemoryCheckInterval = 32;

    private static void CheckFrameMemory(ExecutionContext ctx)
    {
        var frames = ctx.CallStack.Count;
        if ((frames & (FrameMemoryCheckInterval - 1)) != 0)
            return;
        ctx.CheckMemory(); // a heap that is already over the limit reports the memory error, not a call-stack error
        if (ctx.Heap.LogicalBytes + frames * FrameCostBytes > Math.Min(ctx.Heap.MaxBytes, ctx.Limits.MaximumMemoryBytes))
            throw Builtins.ScriptRangeError(CallStackExceededMessage);
    }

    // A frame run by a nested C# activation: it counts against the total depth and against the native re-entry
    // depth, and the real remaining stack is probed so a host thread smaller than the limits assume gets the same
    // catchable RangeError instead of a CLR stack overflow.
    private static void PushManagedFrame(ExecutionContext ctx, CallFrame frame)
    {
        var limits = ctx.Limits;
        if (ctx.CallStack.Count >= limits.MaximumRecursionDepth ||
            ctx.HostActivations >= limits.MaximumNativeReentryDepth ||
            !RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw Builtins.ScriptRangeError(CallStackExceededMessage);
        CheckFrameMemory(ctx);
        ctx.CallStack.Push(frame);
        ctx.HostActivations++;
    }

    // Script-to-script call run by the same ExecuteFrameCore activation: no C# recursion, so only the total depth
    // (and its memory cost) is limited.
    private static void PushInlineFrame(ExecutionContext ctx, CallFrame frame)
    {
        if (ctx.CallStack.Count >= ctx.Limits.MaximumRecursionDepth)
            throw Builtins.ScriptRangeError(CallStackExceededMessage);
        CheckFrameMemory(ctx);
        frame.IsInline = true;
        ctx.CallStack.Push(frame);
    }

    private static void PopManagedFrame(ExecutionContext ctx, CallFrame expectedFrame)
    {
        if (ctx.CallStack.Count == 0)
            return;

        // An exception that escaped inline callees leaves their frames above the one being popped.
        while (ctx.CallStack.Count > 0 && !ReferenceEquals(ctx.CallStack.Peek(), expectedFrame) && ctx.CallStack.Peek().IsInline)
            ctx.CallStack.Pop();
        var popped = ctx.CallStack.Pop();
        if (!ReferenceEquals(popped, expectedFrame))
            throw new InvalidOperationException("VM call stack corruption detected");
        if (!popped.IsInline && ctx.HostActivations > 0)
            ctx.HostActivations--;
    }

    private TsValue? ExecuteFrame(CallFrame frame, BytecodeModule module, ExecutionContext ctx)
    {
        var current = frame;
        while (true)
        {
            try
            {
                return ExecuteFrameCore(current, module, ctx);
            }
            catch (TsThrownException thrown) when (CanDispatchThrow(frame, ctx))
            {
                // Inline callees run in this same activation: unwind them to the innermost one that has a handler,
                // never past the frame this activation was entered with. The filter keeps a frame with nothing to
                // run out of the catch/rethrow chain: each nested rethrow keeps its dispatch frames on the C# stack,
                // which overflowed when unwinding a deep recursion.
                current = ctx.CallStack.Peek();
                while (!ReferenceEquals(current, frame) && current.TryHandlers is not { Count: > 0 })
                {
                    PopManagedFrame(ctx, current);
                    current = ctx.CallStack.Peek();
                }
                if (ReferenceEquals(current, frame) && IsStructuredGenerator(frame))
                {
                    if (!ContinueGeneratorCompletion(frame, new(GeneratorCompletionKind.Throw, thrown.Value), out _))
                        throw;
                    continue;
                }
                if (current.TryHandlers is not { Count: > 0 })
                    throw;

                var handler = current.TryHandlers.Pop();
                current.StackPointer = handler.StackDepth;
                current.Push(thrown.Value);
                current.InstructionPointer = handler.HandlerOffset;
            }
        }
    }

    // True when a frame of this activation (the root frame it was entered with, or an inline callee above it)
    // has a handler to run for the thrown value.
    private static bool CanDispatchThrow(CallFrame root, ExecutionContext ctx)
    {
        if (IsStructuredGenerator(root))
            return true;
        foreach (var f in ctx.CallStack)
        {
            if (f.TryHandlers is { Count: > 0 })
                return true;
            if (ReferenceEquals(f, root))
                return false;
        }
        return false;
    }

    // Exception-filter side effect: marks the generator finished without catching and rethrowing the error.
    private static bool MarkGeneratorDone(TsGeneratorValue generator)
    {
        generator.Done = true;
        return false;
    }

    private void EnsureModuleInitializers(BytecodeModule module, ExecutionContext ctx)
    {
        // Linked images carry the dependency order of their modules; any
        // initialiser not listed there (a lone compiled module) runs afterwards
        // in ordinal order.
        var ordered = module.ModuleInitOrder ?? Array.Empty<string>();
        foreach (var functionName in ordered
            .Where(module.FunctionIndex.ContainsKey)
            .Concat(module.FunctionIndex.Keys
                .Where(name => name.StartsWith("$module_init_", StringComparison.Ordinal) && !ordered.Contains(name))
                .OrderBy(name => name, StringComparer.Ordinal))
            .ToList())
        {
            if (ctx.InitializedModules.Contains(functionName))
                continue;
            ctx.CheckCancellation(); // a context cancelled before it starts has not failed
            // Marked before it runs: a linked image may rename an initializer, which must not start this list again.
            ctx.InitializedModules.Add(functionName);
            try { Execute(module, functionName, null, ctx); }
            catch (Exception failure) when (ctx.RecordFailedInitialization(functionName, failure)) { throw; }
        }
    }

    private TsValue? ExecuteFrameCore(CallFrame frame, BytecodeModule module, ExecutionContext ctx)
    {
        var bytecode = frame.Function.Instructions;
        var strings = frame.Function.StringConstants;

        resume:
        while (frame.InstructionPointer < bytecode.Length)
        {
            ctx.IncrementInstruction();
            ctx.CheckMemory();
            ctx.CheckCancellation();

            int instructionOffset = frame.InstructionPointer;
            byte op = bytecode[frame.InstructionPointer++];

            switch (op)
            {
                // ── Load constants ──

                case Opcodes.Nop: // NOP
                    break;

                case Opcodes.LoadConstI32: // LOAD_CONST_I32
                    frame.Push(TsValue.FromInt32(ReadInt32(bytecode, ref frame.InstructionPointer)));
                    break;

                case Opcodes.LoadConstI64: // LOAD_CONST_I64
                    frame.Push(TsValue.FromInt64(ReadInt64(bytecode, ref frame.InstructionPointer)));
                    break;

                case Opcodes.LoadConstF32: // LOAD_CONST_F32
                    frame.Push(TsValue.FromFloat32(ReadFloat(bytecode, ref frame.InstructionPointer)));
                    break;

                case Opcodes.LoadConstF64: // LOAD_CONST_F64
                    frame.Push(TsValue.FromFloat64(ReadDouble(bytecode, ref frame.InstructionPointer)));
                    break;

                case Opcodes.LoadTemplateText:
                {
                    int descriptor = ReadInt32(bytecode, ref frame.InstructionPointer);
                    int offset = 17; // validated single part, empty raw, present cooked
                    frame.Push(TsValue.FromString(TemplateDescriptor.DecodeText(strings[descriptor], ref offset,
                        () => { ctx.IncrementInstruction(); ctx.CheckCancellation(); })));
                    break;
                }

                case Opcodes.LoadTemplateObject:
                {
                    int descriptor = ReadInt32(bytecode, ref frame.InstructionPointer);
                    frame.Push(GetTemplateObject(module, frame.Function, instructionOffset, strings[descriptor], ctx));
                    break;
                }

                case Opcodes.ResolveTemplateReference:
                {
                    bool computed = ReadInt32(bytecode, ref frame.InstructionPointer) != 0;
                    var rawKey = frame.Pop();
                    var receiver = frame.Peek();
                    if (receiver is TsNull or TsVoid)
                        throw Builtins.ArrayScriptError("TypeError", "Cannot read a tag from a nullish receiver");

                    TsValue selected;
                    if (receiver is TsObjectValue { Value: { NativeStringBacking: null, NativeDateTimestamp: null } obj })
                    {
                        var key = ToPropertyKey(rawKey);
                        if (!obj.Fields.TryGetValue(key, out selected!))
                        {
                            var lookup = module.TaggedReferences?.AtLookup(frame.Function, instructionOffset);
                            if ((!computed || rawKey is TsStringValue) && !ctx.IsDisposed && lookup != null &&
                                ReferenceEquals(obj.TaggedRealm, _taggedRealm) &&
                                ReferenceEquals(obj.TaggedAllocation, lookup.Origin.Seal) &&
                                lookup.Members.TryGetValue(key, out var member))
                            {
                                if (member.Getter)
                                    selected = InvokeResolvedTaggedMethod(member.Body, receiver, [], null, module, ctx, frame, getter: true);
                                else
                                {
                                    ctx.Heap.AccountStringMetadata(2 * IntPtr.Size);
                                    selected = new TsFunctionValue(member.Body.Name)
                                    {
                                        TaggedTarget = member.Body.TaggedCallableIdentity,
                                        TaggedRealm = _taggedRealm
                                    };
                                }
                            }
                            // RT-87: a getter read at a site without member proofs. A proved site keeps
                            // refusing objects other than the allocation it names.
                            else if (lookup == null && TryClassAccessor(receiver, key, module, out var tagAccessor))
                                selected = ReadThroughGetter(tagAccessor, receiver, module, ctx, frame);
                            else selected = TsValue.Null;
                        }
                    }
                    else if (!computed)
                    {
                        string key = ToPropertyKey(rawKey);
                        selected = receiver is TsStringValue text ? NativeString.Read(text, key) : ReadFieldValue(receiver, key);
                    }
                    else
                    {
                        selected = receiver switch
                        {
                            TsRegexValue regex => NativeRegex.ReadProperty(regex, NativeRegex.PropertyKey(rawKey, RegexOwnCall(module, ctx, frame))),
                            TsUint8ArrayValue bytes => Uint8ArrayOperations.ReadElement(bytes, rawKey, Uint8ArrayConversion(module, ctx, frame)),
                            _ => ReadElementValue(receiver, rawKey)
                        };
                    }
                    frame.Push(selected);
                    break;
                }

                case Opcodes.CallTemplateReference:
                {
                    int count = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var arguments = new TsValue[count];
                    for (int at = count - 1; at >= 0; at--) arguments[at] = frame.Pop();
                    if (frame.Pop() is not TsFunctionValue callee || callee.FunctionName.EndsWith("::.ctor", StringComparison.Ordinal))
                        throw Builtins.ArrayScriptError("TypeError", "Template tag is not callable");
                    var receiver = frame.Pop();
                    if (!ctx.IsDisposed && ReferenceEquals(callee.TaggedRealm, _taggedRealm) &&
                        module.TaggedReferences?.LiveTarget(callee.TaggedTarget) is { } target)
                    {
                        frame.Push(InvokeResolvedTaggedMethod(target, receiver, arguments, callee.Captured, module, ctx, frame));
                    }
                    else
                    {
                        // Existing native receiver-sensitive dispatch retains its
                        // previous channel. This receiver applies only to an
                        // ordinary managed callable selected on a plain object.
                        var invocation = receiver is TsObjectValue { Value: { NativeStringBacking: null, NativeDateTimestamp: null } } &&
                            !NativeString.IsIntrinsicReference(callee) && !NativeString.IsBackingReference(callee) &&
                            !NativeString.IsMethod(callee.FunctionName) && !NativeSet.IsMethod(callee.FunctionName) &&
                            !NativeMap.IsMethod(callee.FunctionName) && !NativeRegex.IsIntrinsicReference(callee) &&
                            NativeDate.GetIntrinsicMethod(callee) == null && !TryGeneratorReference(callee, out _)
                            ? receiver : null;
                        frame.Push(InvokeCallableCore(callee, arguments, module, ctx, frame, invocation, false, ordinaryDynamic: true));
                    }
                    break;
                }

                case Opcodes.ResolveTypedDotTag:
                {
                    var receiver = frame.Peek();
                    if (receiver is TsNull or TsVoid)
                        throw Builtins.ArrayScriptError("TypeError", "Cannot read a tag from a nullish receiver");
                    var dot = module.TypedDotTags!;
                    var site = dot.AtResolve(frame.Function, instructionOffset);
                    var plain = PlainTypedDotReceiver(receiver);
                    TsValue selected;
                    if (site.Getter && TryOverriddenBody(site.Body, receiver, module, out int overrideGetter))
                    {
                        // RT-87: the receiver redeclares the getter. Its frame is not a proved one.
                        selected = overrideGetter < 0
                            ? TsValue.Void
                            : InvokeResolvedTaggedMethod(module.Functions[overrideGetter], receiver, [], null, module, ctx, frame);
                    }
                    else if (site.Getter)
                    {
                        // The same exact declaration selected by the old direct Call.
                        // A nonplain receiver enters an unmarked frame and remains
                        // detached when the selected value is invoked later.
                        selected = InvokeResolvedTaggedMethod(site.Body, receiver, [], null, module, ctx, frame,
                            typedDotGetter: plain != null && !ctx.IsDisposed ? dot.ImageIdentity : null);
                    }
                    else if (plain != null && plain.Fields.TryGetValue(site.Key, out var own))
                        selected = own;
                    else
                        selected = site.Receipt;
                    frame.Push(selected);
                    frame.Push(site.Receipt);
                    break;
                }

                case Opcodes.InvokeTypedDotTag:
                {
                    int count = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var args = new TsValue[count];
                    for (int at = count - 1; at >= 0; --at) args[at] = frame.Pop();
                    var dot = module.TypedDotTags!;
                    var site = dot.AtInvoke(frame.Function, instructionOffset);
                    if (!ReferenceEquals(frame.Pop(), site.Receipt))
                        throw new BytecodeVerificationException("Typed dot tag invocation without its paired resolution");
                    var selected = frame.Pop();
                    var receiver = frame.Pop();
                    if (!site.Getter && ReferenceEquals(selected, site.Receipt))
                    {
                        var body = TryOverriddenMethod(site.Body, receiver, module, out int overrideTag)
                            ? module.Functions[overrideTag] : site.Body;
                        frame.Push(InvokeResolvedTaggedMethod(body, receiver, args, null, module, ctx, frame));
                        break;
                    }
                    if (selected is not TsFunctionValue callable || callable.FunctionName.EndsWith("::.ctor", StringComparison.Ordinal))
                        throw Builtins.ArrayScriptError("TypeError", "Template tag is not callable");

                    if (PlainTypedDotReceiver(receiver) == null)
                    {
                        frame.Push(InvokeCallableCore(callable, args, module, ctx, frame, null, false, ordinaryDynamic: true));
                        break;
                    }
                    if (callable.TypedDotCallable is { } proof)
                    {
                        if (ctx.IsDisposed || !ReferenceEquals(proof.Context, ctx.TypedDotContextIdentity) ||
                            !ReferenceEquals(proof.Image, dot.ImageIdentity) || dot.LiveTarget(proof.Target) is not { } target)
                            throw Builtins.ArrayScriptError("TypeError", "Managed template tag is not live in this execution");
                        frame.Push(InvokeResolvedTaggedMethod(target, receiver, args, callable.Captured, module, ctx, frame));
                        break;
                    }
                    bool realNative = NativeString.IsIntrinsicReference(callable) || NativeString.IsBackingReference(callable) ||
                        NativeSet.IsIntrinsicReference(callable) || NativeMap.IsIntrinsicReference(callable) ||
                        NativeRegex.IsIntrinsicReference(callable) || NativeDate.GetIntrinsicMethod(callable) != null ||
                        TryGeneratorReference(callable, out _);
                    if (!realNative && (NativeString.IsMethod(callable.FunctionName) ||
                        NativeSet.IsMethod(callable.FunctionName) || NativeMap.IsMethod(callable.FunctionName)))
                        throw Builtins.ArrayScriptError("TypeError", "Template tag is not a native reference");
                    frame.Push(InvokeCallableCore(callable, args, module, ctx, frame,
                        realNative ? null : receiver, false, ordinaryDynamic: true, preserveDeclaredDetachment: true));
                    break;
                }

                case Opcodes.CheckTemplateReceiver:
                {
                    int selector = ReadInt32(bytecode, ref frame.InstructionPointer);
                    if (frame.Peek() is TsNull or TsVoid)
                        throw Builtins.ArrayScriptError("TypeError", "Cannot read a tag from a nullish receiver");
                    if (selector >= 0 && !module.FunctionIndex.ContainsKey(strings[selector]))
                        throw new InvalidOperationException("Declared template method has no managed target");
                    break;
                }

                case Opcodes.CallTemplateMethod:
                {
                    int selector = ReadInt32(bytecode, ref frame.InstructionPointer);
                    int count = ReadInt32(bytecode, ref frame.InstructionPointer);
                    if (!module.FunctionIndex.TryGetValue(strings[selector], out int index))
                        throw new InvalidOperationException("Declared template method has no managed target");
                    var positional = new TsValue[count];
                    for (int i = count - 1; i >= 0; i--) positional[i] = frame.Pop();
                    if (module.Methods.Overridden is { } tags && tags[index] is { } overriddenTag &&
                        positional is [TsObjectValue { Value.IsScriptInstance: true } tagged, ..])
                        index = module.Methods.Select(overriddenTag, index, tagged.Value.TypeName);
                    var method = module.Functions[index];
                    _profile.RecordCall(module.Name, method.Name);
                    var methodFrame = CreateCallFrame(method, frame, positional, ctx);
                    if (method.IsGenerator)
                        frame.Push(new TsGeneratorValue(module, methodFrame));
                    else
                        frame.Push(ExecuteManagedFrame(method, methodFrame, module, ctx));
                    break;
                }

                case Opcodes.LoadConstString: // LOAD_CONST_STRING
                {
                    int idx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    frame.Push(TsValue.FromString(strings[idx]));
                    break;
                }

                case Opcodes.LoadConstBool: // LOAD_CONST_BOOL
                    frame.Push(new TsBoolValue(bytecode[frame.InstructionPointer++] != 0));
                    break;

                case Opcodes.LoadConstNull: // LOAD_CONST_NULL
                    frame.Push(TsValue.Null);
                    break;

                case Opcodes.LoadConstVoid: // LOAD_CONST_VOID / undefined
                    frame.Push(TsValue.Void);
                    break;

                case Opcodes.LoadConstRegex: // LOAD_CONST_REGEX
                {
                    int idx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var encoded = strings[idx];
                    int separator = encoded.IndexOf('\0');
                    var pattern = separator >= 0 ? encoded[..separator] : encoded;
                    var flags = separator >= 0 ? encoded[(separator + 1)..] : "";
                    frame.Push(CreateRegex(pattern, flags));
                    break;
                }

                case Opcodes.LoadConstU64: // LOAD_CONST_U64
                    frame.Push(TsValue.FromUInt64(ReadUInt64(bytecode, ref frame.InstructionPointer)));
                    break;

                case Opcodes.LoadConstBigInt: // LOAD_CONST_BIGINT
                {
                    int idx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    frame.Push(TsValue.FromBigInt(BigInteger.Parse(strings[idx], CultureInfo.InvariantCulture)));
                    break;
                }

                case Opcodes.LoadConstDecimal: // LOAD_CONST_DECIMAL
                {
                    var decimals = frame.Function.DecimalConstants;
                    int idx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    frame.Push(TsValue.FromDecimal(decimals[idx]));
                    break;
                }

                // ── Variables ──

                case Opcodes.LoadLocal: // LOAD_LOCAL
                {
                    int idx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    frame.Push(frame.Locals[idx]);
                    break;
                }

                case Opcodes.StoreLocal: // STORE_LOCAL
                {
                    int idx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    frame.Locals[idx] = frame.Pop();
                    break;
                }

                case Opcodes.LoadArg: // LOAD_ARG
                {
                    int idx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    frame.Push(frame.Locals[idx]);
                    break;
                }

                case Opcodes.LoadThis: // LOAD_THIS
                    frame.Push(frame.Locals[0]);
                    break;

                case Opcodes.LoadInvocationReceiver:
                    frame.Push(frame.InvocationReceiver);
                    break;

                case Opcodes.LoadField: // LOAD_FIELD
                {
                    int fieldIdx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var fieldName = strings[fieldIdx];
                    var receiver = frame.Pop();
                    // RT-87: an own field of a class instance wins; only a miss looks for a getter.
                    if (receiver is TsObjectValue { Value.HasClassAccessors: true } instance)
                    {
                        if (instance.Value.Fields.TryGetValue(fieldName, out var ownValue))
                        {
                            frame.Push(ownValue);
                            break;
                        }
                        if (module.Accessors.TryFind(instance.Value.TypeName, fieldName, out var read))
                        {
                            if (read.Getter < 0)
                            {
                                frame.Push(TsValue.Void);
                                break;
                            }
                            frame = EnterAccessor(read.Getter, [receiver], discard: false, module, ctx, frame);
                            bytecode = frame.Function.Instructions;
                            strings = frame.Function.StringConstants;
                            continue;
                        }
                    }
                    var loaded = receiver switch
                    {
                        TsStringValue text => NativeString.Read(text, fieldName),
                        TsObjectValue { Value.NativeDateTimestamp: not null } date =>
                            ReadDateLocalProperty(date, fieldName, module),
                        // RT-55 stage 3. ReadFieldValue stays lenient on purpose: `in`, object rest and the template
                        // paths share it. Only this opcode (the `x.y` read itself) honours the option.
                        TsNull or TsVoid when ctx.ThrowOnNullishRead => throw NullishReadError(receiver, fieldName),
                        _ => ReadFieldValue(receiver, fieldName),
                    };
                    // RT-97: a name no field holds may be a method of the receiver's class.
                    if (loaded is TsVoid)
                    {
                        if (frame.Function.ReadsMethodsByName && TryReadMethod(receiver, fieldName, module, ctx, out var named))
                            loaded = named;
                        else if (receiver is TsFunctionValue { IsMethodValue: true } function && fieldName == "name")
                            loaded = MethodName(function);
                    }
                    frame.Push(loaded);
                    break;
                }

                case Opcodes.HasOrdinaryIn:
                {
                    var receiver = frame.Pop();
                    var key = frame.Pop();
                    frame.Push(new TsBoolValue(HasOrdinaryIn(receiver, key, module, ctx, frame)));
                    break;
                }

                case Opcodes.HasFieldLiteral:
                {
                    int fieldIdx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var fieldName = strings[fieldIdx];
                    var receiver = frame.Pop();
                    // RT-61: `in` on a primitive or nullish receiver is a TypeError in JS (was true/false).
                    if (receiver is TsNull or TsVoid or TsStringValue or TsBoolValue or TsInt32Value or TsInt64Value or TsUInt64Value
                        or TsBigIntValue or TsFloat32Value or TsFloat64Value or TsDecimalValue)
                        throw InOperatorTypeError(fieldName, receiver);
                    // Only TsObject gets own-key semantics; preserve the old read/compare
                    // result for other receivers.
                    bool hasField = TryClassAccessor(receiver, fieldName, module, out _) ||
                        frame.Function.ReadsMethodsByName && TryFindMethod(receiver, fieldName, module, out _) ||
                        (receiver is TsObjectValue objVal
                        ? objVal.Value.Fields.ContainsKey(fieldName) ||
                            (objVal.Value.NativeStringBacking != null && NativeString.IsVirtualBoxProperty(objVal.Value, fieldName))
                        : receiver is TsSetValue
                            ? NativeSet.HasProperty(fieldName)
                            : receiver is TsRegexValue regex
                                ? NativeRegex.HasProperty(regex, fieldName)
                            : receiver is TsMapValue map
                                ? NativeMap.HasProperty(map, fieldName)
                                : receiver is TsArrayValue { Value.IsTemplateFrozen: true } array
                                    ? HasTemplateProperty(array.Value, fieldName)
                                    : (receiver is TsArrayValue matchArray && matchArray.HasMatchProperty(fieldName))
                                        || (receiver is TsArrayValue own
                                            ? fieldName == "length" || (TryObjectRestIndex(fieldName, out int ownIndex) && ownIndex < own.Value.Count && !own.Value.IsHole(ownIndex))
                                            : !StrictEquals(ReadFieldValue(receiver, fieldName), TsValue.Void)));
                    frame.Push(new TsBoolValue(hasField));
                    break;
                }

                case Opcodes.StoreField: // STORE_FIELD
                {
                    int fieldIdx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var fieldName = strings[fieldIdx];
                    var value = frame.Pop();
                    var obj = frame.Pop();
                    if (TryClassAccessor(obj, fieldName, module, out var write))
                    {
                        if (write.Setter < 0)
                            throw GetterOnlyError(obj, fieldName);
                        frame = EnterAccessor(write.Setter, [obj, value], discard: true, module, ctx, frame);
                        bytecode = frame.Function.Instructions;
                        strings = frame.Function.StringConstants;
                        continue;
                    }
                    if (obj is TsArrayValue { Value.IsTemplateFrozen: true } template)
                        template.Value.CheckTemplateWrite();
                    else if (obj is TsObjectValue { Value.NativeStringBacking: not null } box)
                        NativeString.WriteBox(box.Value, fieldName, value);
                    else if (obj is TsObjectValue objVal)
                        objVal.Value.SetField(fieldName, value, ctx);
                    // AI: la escritura por punto sobre `null` lanza, como el
                    // camino de índice (`StoreElement`); los demás receptores
                    // no-objeto conservan el no-op silencioso de hoy.
                    else if (obj is TsMapValue map)
                        NativeMap.WriteProperty(map, fieldName, value);
                    else if (obj is TsSetValue && fieldName == "size")
                        throw NativeSet.TypeError(NativeSet.ReadonlySizeMessage);
                    else if (obj is TsRegexValue regex)
                        NativeRegex.WriteProperty(regex, fieldName, value);
                    else if (obj is TsNull or TsVoid)
                        throw NullishStoreError(obj, fieldName);
                    break;
                }

                case Opcodes.CopyObjectFields:
                {
                    var source = frame.Pop();
                    var target = frame.Pop();
                    if (target is TsObjectValue targetObject)
                    {
                        CopyOwnObjectFields(source, targetObject.Value, ctx);
                    }
                    break;
                }

                case Opcodes.EnumerateKeys:
                {
                    var source = frame.Pop();
                    var keys = ctx.Heap.AllocateArray();
                    switch (source)
                    {
                        case TsObjectValue ordinaryObject when ordinaryObject.Value.TypeName == "Object":
                        {
                            var indexes = new List<(uint Index, string Key)>();
                            var names = new List<string>();
                            foreach (var key in ordinaryObject.Value.Fields.Keys)
                            {
                                if (NativeObjectKeys.IsHiddenKey(ordinaryObject.Value, key))
                                    continue;
                                if (uint.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                                    && index != uint.MaxValue
                                    && string.Equals(key, index.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                                    indexes.Add((index, key));
                                else
                                    names.Add(key);
                            }

                            indexes.Sort(static (left, right) => left.Index.CompareTo(right.Index));
                            foreach (var entry in indexes)
                                keys.Add(TsValue.FromString(entry.Key));
                            foreach (var name in names)
                                keys.Add(TsValue.FromString(name));
                            break;
                        }
                        case TsObjectValue objectValue:
                            foreach (var key in objectValue.Value.Fields.Keys)
                                if (!NativeObjectKeys.IsHiddenKey(objectValue.Value, key))
                                    keys.Add(TsValue.FromString(key));
                            break;
                        case TsArrayValue arrayValue:
                            for (int i = 0; i < arrayValue.Value.Count; i++)
                                if (!arrayValue.Value.IsHole(i))
                                    keys.Add(TsValue.FromString(i.ToString(CultureInfo.InvariantCulture)));
                            break;
                        case TsUint8ArrayValue bytes:
                            for (int i = 0; i < bytes.Length; i++)
                                keys.Add(TsValue.FromString(i.ToString(CultureInfo.InvariantCulture)));
                            break;
                        case TsStringValue stringValue:
                            for (int i = 0; i < stringValue.Value.Length; i++)
                                keys.Add(TsValue.FromString(i.ToString(CultureInfo.InvariantCulture)));
                            break;
                        case TsNull or TsVoid:
                            throw new InvalidOperationException("Cannot enumerate keys of null or undefined");
                    }
                    frame.Push(new TsArrayValue(keys));
                    break;
                }

                case Opcodes.ArraySliceFrom:
                {
                    int start = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var source = frame.Pop();
                    if (source is TsNull or TsVoid)
                        throw NotIterableError(source);
                    // RT-61: a string, Set, Map or typed-array source is iterated like `[...source]`; a
                    // non-iterable (5, {}, true) throws a script TypeError.
                    if (source is not TsArrayValue arrayValue)
                    {
                        arrayValue = new TsArrayValue(MaterializeIterable(source, module, ctx, frame, ordinary: true));
                        if (start <= 0) // the fresh array is already the whole rest
                        {
                            frame.Push(arrayValue);
                            break;
                        }
                    }
                    // Allocate only the observable suffix; do not retain a backing
                    // array or expose host collections through the rest binding.
                    int first = Math.Clamp(start, 0, arrayValue.Value.Count);
                    int remaining = arrayValue.Value.Count - first;
                    ctx.Debit(remaining);
                    var suffix = ctx.Heap.AllocateArray(remaining);
                    for (int i = 0; i < remaining; i++)
                    {
                        CheckpointCancellation(ctx, i);
                        suffix.Add(arrayValue.Value.Get(first + i));
                    }
                    frame.Push(new TsArrayValue(suffix));
                    break;
                }

                case Opcodes.NormalizeObjectRestKey:
                {
                    var key = frame.Pop();
                    frame.Push(NormalizeObjectRestKey(frame.Pop(), key));
                    break;
                }

                case Opcodes.LoadObjectRestKey:
                {
                    var normalized = frame.Pop();
                    var raw = frame.Pop();
                    var restReceiver = frame.Pop();
                    if (restReceiver is TsVoid && ctx.ThrowOnNullishRead)
                        throw NullishReadError(restReceiver, raw);
                    frame.Push(TryElementAccessor(restReceiver, raw, module, out _, out var restAccessor)
                        ? ReadThroughGetter(restAccessor, restReceiver, module, ctx, frame)
                        : raw is TsStringValue restName && frame.Function.ReadsMethodsByName &&
                            TryReadMethod(restReceiver, restName.Value, module, ctx, out var restMethod)
                            ? restMethod
                            : ReadObjectRestKey(restReceiver, raw, normalized));
                    break;
                }

                case Opcodes.ObjectRest:
                case Opcodes.ObjectRestComputed:
                {
                    int excludedCount = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var excluded = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < excludedCount; i++)
                    {
                        var key = frame.Pop();
                        if (op == Opcodes.ObjectRest)
                            excluded.Add(ToPropertyKey(key));
                        else if (key is TsStringValue text)
                            excluded.Add(text.Value);
                        else if (key is not TsVoid)
                            throw new InvalidOperationException("Computed object rest requires normalized property keys");
                    }
                    var source = frame.Pop();
                    if (source is TsNull or TsVoid)
                        throw NullishDestructureError(source);
                    if (source is not (TsObjectValue or TsArrayValue or TsStringValue or TsUint8ArrayValue
                        or TsInt32Value or TsFloat64Value or TsBoolValue))
                        throw new InvalidOperationException("Object rest binding requires an object value");
                    var copy = ctx.Heap.AllocateObject("Object");
                    CopyOwnObjectFields(source, copy, ctx, excluded);
                    frame.Push(new TsObjectValue(copy));
                    break;
                }

                case Opcodes.LoadGlobal: // LOAD_GLOBAL
                {
                    int globalIdx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var globalName = strings[globalIdx];
                    frame.Push(ctx.Globals.TryGetValue(globalName, out var value) ? value : TsValue.Null);
                    break;
                }

                case Opcodes.StoreGlobal: // STORE_GLOBAL
                {
                    int globalIdx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var globalName = strings[globalIdx];
                    ctx.Globals[globalName] = frame.Pop();
                    break;
                }

                // ── I32 arithmetic ──

                case Opcodes.AddI32: // ADD_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromInt32(AsInt32(left) + AsInt32(right)));
                    break;
                }
                case Opcodes.SubI32: // SUB_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromInt32(AsInt32(left) - AsInt32(right)));
                    break;
                }
                case Opcodes.MulI32: // MUL_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromInt32(AsInt32(left) * AsInt32(right)));
                    break;
                }
                case Opcodes.DivI32: // DIV_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    int r = AsInt32(right);
                    if (r == 0) throw new InvalidOperationException("Division by zero");
                    frame.Push(TsValue.FromInt32(AsInt32(left) / r));
                    break;
                }
                case Opcodes.ModI32: // MOD_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    int r = AsInt32(right);
                    if (r == 0) throw new InvalidOperationException("Division by zero");
                    frame.Push(TsValue.FromInt32(AsInt32(left) % r));
                    break;
                }
                case Opcodes.NegI32: // NEG_I32
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromInt32(-AsInt32(val)));
                    break;
                }

                case Opcodes.DynBinary:
                {
                    var kind = (TypeSharp.IR.DynBinaryKind)bytecode[frame.InstructionPointer++];
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(kind switch
                    {
                        TypeSharp.IR.DynBinaryKind.AddPlus => NumericOps.Plus(left, right),
                        TypeSharp.IR.DynBinaryKind.Sub => NumericOps.Arith(NumericOps.DynKind.Sub, left, right),
                        TypeSharp.IR.DynBinaryKind.Mul => NumericOps.Arith(NumericOps.DynKind.Mul, left, right),
                        TypeSharp.IR.DynBinaryKind.Div => NumericOps.Arith(NumericOps.DynKind.Div, left, right),
                        TypeSharp.IR.DynBinaryKind.Mod => NumericOps.Arith(NumericOps.DynKind.Mod, left, right),
                        TypeSharp.IR.DynBinaryKind.Lt => new TsBoolValue(NumericOps.Lt(left, right)),
                        TypeSharp.IR.DynBinaryKind.Le => new TsBoolValue(NumericOps.Le(left, right)),
                        TypeSharp.IR.DynBinaryKind.Gt => new TsBoolValue(NumericOps.Gt(left, right)),
                        TypeSharp.IR.DynBinaryKind.Ge => new TsBoolValue(NumericOps.Ge(left, right)),
                        TypeSharp.IR.DynBinaryKind.StepAdd => NumericOps.Step(left, 1),
                        _ => NumericOps.Step(left, -1),
                    });
                    break;
                }
                case Opcodes.DynUnary:
                {
                    var kind = (TypeSharp.IR.DynUnaryKind)bytecode[frame.InstructionPointer++];
                    var value = frame.Pop();
                    frame.Push(kind switch
                    {
                        TypeSharp.IR.DynUnaryKind.Neg => NumericOps.Neg(value),
                        TypeSharp.IR.DynUnaryKind.TruncInt64 => NumericOps.TruncInt64(value),
                        TypeSharp.IR.DynUnaryKind.ToInt32 => TsValue.FromInt32(NumericOps.JsToInt32(value)),
                        _ => NumericOps.Coerce(value),
                    });
                    break;
                }

                case Opcodes.AddOrdinaryPlus:
                {
                    var fallback = (OrdinaryPlusFallback)bytecode[frame.InstructionPointer++];
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(AddOrdinaryPlus(left, right, fallback));
                    break;
                }

                // ── I64 arithmetic ──

                case Opcodes.AddI64: // ADD_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(NumericOps.Arith(NumericOps.DynKind.Add, left, right)); break; }
                    frame.Push(TsValue.FromInt64(AsInt64(left) + AsInt64(right)));
                    break;
                }
                case Opcodes.SubI64: // SUB_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(NumericOps.Arith(NumericOps.DynKind.Sub, left, right)); break; }
                    frame.Push(TsValue.FromInt64(AsInt64(left) - AsInt64(right)));
                    break;
                }
                case Opcodes.MulI64: // MUL_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(NumericOps.Arith(NumericOps.DynKind.Mul, left, right)); break; }
                    frame.Push(TsValue.FromInt64(AsInt64(left) * AsInt64(right)));
                    break;
                }
                case Opcodes.DivI64: // DIV_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(NumericOps.Arith(NumericOps.DynKind.Div, left, right)); break; }
                    long r = AsInt64(right);
                    if (r == 0) throw new InvalidOperationException("Division by zero");
                    frame.Push(TsValue.FromInt64(AsInt64(left) / r));
                    break;
                }
                case Opcodes.ModI64: // MOD_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(NumericOps.Arith(NumericOps.DynKind.Mod, left, right)); break; }
                    long r = AsInt64(right);
                    if (r == 0) throw new InvalidOperationException("Division by zero");
                    frame.Push(TsValue.FromInt64(AsInt64(left) % r));
                    break;
                }
                case Opcodes.NegI64: // NEG_I64
                {
                    var val = frame.Pop();
                    if (NumericOps.IsBig(val)) { frame.Push(NumericOps.Neg(val)); break; }
                    frame.Push(TsValue.FromInt64(-AsInt64(val)));
                    break;
                }

                // ── U64 arithmetic ──

                case Opcodes.AddU64: // ADD_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (UsesBigIntSemantics(left, right))
                    {
                        frame.Push(TsValue.FromBigInt(AsBigInteger(left) + AsBigInteger(right)));
                        break;
                    }
                    frame.Push(TsValue.FromUInt64(AsUInt64(left) + AsUInt64(right)));
                    break;
                }
                case Opcodes.SubU64: // SUB_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (UsesBigIntSemantics(left, right))
                    {
                        frame.Push(TsValue.FromBigInt(AsBigInteger(left) - AsBigInteger(right)));
                        break;
                    }
                    frame.Push(TsValue.FromUInt64(AsUInt64(left) - AsUInt64(right)));
                    break;
                }
                case Opcodes.MulU64: // MUL_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (UsesBigIntSemantics(left, right))
                    {
                        frame.Push(TsValue.FromBigInt(AsBigInteger(left) * AsBigInteger(right)));
                        break;
                    }
                    frame.Push(TsValue.FromUInt64(AsUInt64(left) * AsUInt64(right)));
                    break;
                }
                case Opcodes.DivU64: // DIV_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (UsesBigIntSemantics(left, right))
                    {
                        var divisor = AsBigInteger(right);
                        if (divisor == BigInteger.Zero) throw new InvalidOperationException("Division by zero");
                        frame.Push(TsValue.FromBigInt(AsBigInteger(left) / divisor));
                        break;
                    }
                    ulong r = AsUInt64(right);
                    if (r == 0) throw new InvalidOperationException("Division by zero");
                    frame.Push(TsValue.FromUInt64(AsUInt64(left) / r));
                    break;
                }
                case Opcodes.ModU64: // MOD_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (UsesBigIntSemantics(left, right))
                    {
                        var divisor = AsBigInteger(right);
                        if (divisor == BigInteger.Zero) throw new InvalidOperationException("Division by zero");
                        frame.Push(TsValue.FromBigInt(AsBigInteger(left) % divisor));
                        break;
                    }
                    ulong r = AsUInt64(right);
                    if (r == 0) throw new InvalidOperationException("Division by zero");
                    frame.Push(TsValue.FromUInt64(AsUInt64(left) % r));
                    break;
                }
                case Opcodes.AndU64: // AND_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(UsesBigIntSemantics(left, right)
                        ? TsValue.FromBigInt(AsBigInteger(left) & AsBigInteger(right))
                        : TsValue.FromUInt64(AsUInt64(left) & AsUInt64(right)));
                    break;
                }
                case Opcodes.OrU64: // OR_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(UsesBigIntSemantics(left, right)
                        ? TsValue.FromBigInt(AsBigInteger(left) | AsBigInteger(right))
                        : TsValue.FromUInt64(AsUInt64(left) | AsUInt64(right)));
                    break;
                }
                case Opcodes.XorU64: // XOR_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(UsesBigIntSemantics(left, right)
                        ? TsValue.FromBigInt(AsBigInteger(left) ^ AsBigInteger(right))
                        : TsValue.FromUInt64(AsUInt64(left) ^ AsUInt64(right)));
                    break;
                }
                case Opcodes.NotU64: // NOT_U64
                {
                    var value = frame.Pop();
                    frame.Push(value is TsBigIntValue
                        ? TsValue.FromBigInt(~AsBigInteger(value))
                        : TsValue.FromUInt64(~AsUInt64(value)));
                    break;
                }
                case Opcodes.ShlU64: // SHL_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(UsesBigIntSemantics(left, right)
                        ? TsValue.FromBigInt(EngineCeilings.Shift(AsBigInteger(left), ShiftCount(right), left: true))
                        : TsValue.FromUInt64(AsUInt64(left) << AsInt32(right)));
                    break;
                }
                case Opcodes.ShrU64: // SHR_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(UsesBigIntSemantics(left, right)
                        ? TsValue.FromBigInt(EngineCeilings.Shift(AsBigInteger(left), ShiftCount(right), left: false))
                        : TsValue.FromUInt64(AsUInt64(left) >> AsInt32(right)));
                    break;
                }

                // ── F64 arithmetic ──

                case Opcodes.AddF64: // ADD_F64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromFloat64(AsFloat64(left) + AsFloat64(right)));
                    break;
                }
                case Opcodes.SubF64: // SUB_F64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromFloat64(AsFloat64(left) - AsFloat64(right)));
                    break;
                }
                case Opcodes.MulF64: // MUL_F64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromFloat64(AsFloat64(left) * AsFloat64(right)));
                    break;
                }
                case Opcodes.DivF64: // DIV_F64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromFloat64(AsFloat64(left) / AsFloat64(right)));
                    break;
                }
                case Opcodes.ModF64: // MOD_F64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromFloat64(AsFloat64(left) % AsFloat64(right)));
                    break;
                }
                case Opcodes.NegF64: // NEG_F64
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromFloat64(-AsFloat64(val)));
                    break;
                }

                // ── F32 arithmetic ──

                case Opcodes.AddF32: // ADD_F32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromFloat32(AsFloat32(left) + AsFloat32(right)));
                    break;
                }
                case Opcodes.SubF32: // SUB_F32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromFloat32(AsFloat32(left) - AsFloat32(right)));
                    break;
                }
                case Opcodes.MulF32: // MUL_F32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromFloat32(AsFloat32(left) * AsFloat32(right)));
                    break;
                }
                case Opcodes.DivF32: // DIV_F32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromFloat32(AsFloat32(left) / AsFloat32(right)));
                    break;
                }
                case Opcodes.NegF32: // NEG_F32
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromFloat32(-AsFloat32(val)));
                    break;
                }

                // ── I32 bitwise ──

                case Opcodes.AndI32: // AND_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromInt32(AsInt32Wrap(left) & AsInt32Wrap(right)));
                    break;
                }
                case Opcodes.OrI32: // OR_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromInt32(AsInt32Wrap(left) | AsInt32Wrap(right)));
                    break;
                }
                case Opcodes.XorI32: // XOR_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromInt32(AsInt32Wrap(left) ^ AsInt32Wrap(right)));
                    break;
                }
                case Opcodes.NotI32: // NOT_I32
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromInt32(~AsInt32Wrap(val)));
                    break;
                }

                // ── I32 comparison ──

                case Opcodes.CmpEqI32: // CMP_EQ_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsInt32(left) == AsInt32(right)));
                    break;
                }
                case Opcodes.CmpNeI32: // CMP_NE_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsInt32(left) != AsInt32(right)));
                    break;
                }
                case Opcodes.CmpLtI32: // CMP_LT_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsInt32(left) < AsInt32(right)));
                    break;
                }
                case Opcodes.CmpLeI32: // CMP_LE_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsInt32(left) <= AsInt32(right)));
                    break;
                }
                case Opcodes.CmpGtI32: // CMP_GT_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsInt32(left) > AsInt32(right)));
                    break;
                }
                case Opcodes.CmpGeI32: // CMP_GE_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsInt32(left) >= AsInt32(right)));
                    break;
                }

                // ── I64 comparison ──

                case Opcodes.CmpEqI64: // CMP_EQ_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(new TsBoolValue(NumericOps.Eq(left, right))); break; }
                    frame.Push(new TsBoolValue(AsInt64(left) == AsInt64(right)));
                    break;
                }
                case Opcodes.CmpNeI64: // CMP_NE_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(new TsBoolValue(!NumericOps.Eq(left, right))); break; }
                    frame.Push(new TsBoolValue(AsInt64(left) != AsInt64(right)));
                    break;
                }
                case Opcodes.CmpLtI64: // CMP_LT_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(new TsBoolValue(NumericOps.Lt(left, right))); break; }
                    frame.Push(new TsBoolValue(AsInt64(left) < AsInt64(right)));
                    break;
                }
                case Opcodes.CmpLeI64: // CMP_LE_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(new TsBoolValue(NumericOps.Le(left, right))); break; }
                    frame.Push(new TsBoolValue(AsInt64(left) <= AsInt64(right)));
                    break;
                }
                case Opcodes.CmpGtI64: // CMP_GT_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(new TsBoolValue(NumericOps.Gt(left, right))); break; }
                    frame.Push(new TsBoolValue(AsInt64(left) > AsInt64(right)));
                    break;
                }
                case Opcodes.CmpGeI64: // CMP_GE_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(new TsBoolValue(NumericOps.Ge(left, right))); break; }
                    frame.Push(new TsBoolValue(AsInt64(left) >= AsInt64(right)));
                    break;
                }

                // ── U64 comparison ──

                case Opcodes.CmpEqU64: // CMP_EQ_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (UsesBigIntSemantics(left, right))
                    {
                        frame.Push(new TsBoolValue(AsBigInteger(left) == AsBigInteger(right)));
                        break;
                    }
                    frame.Push(new TsBoolValue(AsUInt64(left) == AsUInt64(right)));
                    break;
                }
                case Opcodes.CmpNeU64: // CMP_NE_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (UsesBigIntSemantics(left, right))
                    {
                        frame.Push(new TsBoolValue(AsBigInteger(left) != AsBigInteger(right)));
                        break;
                    }
                    frame.Push(new TsBoolValue(AsUInt64(left) != AsUInt64(right)));
                    break;
                }
                case Opcodes.CmpLtU64: // CMP_LT_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (UsesBigIntSemantics(left, right))
                    {
                        frame.Push(new TsBoolValue(AsBigInteger(left) < AsBigInteger(right)));
                        break;
                    }
                    frame.Push(new TsBoolValue(AsUInt64(left) < AsUInt64(right)));
                    break;
                }
                case Opcodes.CmpLeU64: // CMP_LE_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (UsesBigIntSemantics(left, right))
                    {
                        frame.Push(new TsBoolValue(AsBigInteger(left) <= AsBigInteger(right)));
                        break;
                    }
                    frame.Push(new TsBoolValue(AsUInt64(left) <= AsUInt64(right)));
                    break;
                }
                case Opcodes.CmpGtU64: // CMP_GT_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (UsesBigIntSemantics(left, right))
                    {
                        frame.Push(new TsBoolValue(AsBigInteger(left) > AsBigInteger(right)));
                        break;
                    }
                    frame.Push(new TsBoolValue(AsUInt64(left) > AsUInt64(right)));
                    break;
                }
                case Opcodes.CmpGeU64: // CMP_GE_U64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (UsesBigIntSemantics(left, right))
                    {
                        frame.Push(new TsBoolValue(AsBigInteger(left) >= AsBigInteger(right)));
                        break;
                    }
                    frame.Push(new TsBoolValue(AsUInt64(left) >= AsUInt64(right)));
                    break;
                }

                // ── F64 comparison ──

                case Opcodes.CmpEqF64: // CMP_EQ_F64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsFloat64(left) == AsFloat64(right)));
                    break;
                }
                case Opcodes.CmpNeF64: // CMP_NE_F64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsFloat64(left) != AsFloat64(right)));
                    break;
                }
                case Opcodes.CmpLtF64: // CMP_LT_F64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsFloat64(left) < AsFloat64(right)));
                    break;
                }
                case Opcodes.CmpLeF64: // CMP_LE_F64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsFloat64(left) <= AsFloat64(right)));
                    break;
                }
                case Opcodes.CmpGtF64: // CMP_GT_F64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsFloat64(left) > AsFloat64(right)));
                    break;
                }
                case Opcodes.CmpGeF64: // CMP_GE_F64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsFloat64(left) >= AsFloat64(right)));
                    break;
                }

                // ── F32 comparison ──

                case Opcodes.CmpEqF32: // CMP_EQ_F32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsFloat32(left) == AsFloat32(right)));
                    break;
                }
                case Opcodes.CmpNeF32: // CMP_NE_F32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsFloat32(left) != AsFloat32(right)));
                    break;
                }
                case Opcodes.CmpLtF32: // CMP_LT_F32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsFloat32(left) < AsFloat32(right)));
                    break;
                }
                case Opcodes.CmpLeF32: // CMP_LE_F32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsFloat32(left) <= AsFloat32(right)));
                    break;
                }
                case Opcodes.CmpGtF32: // CMP_GT_F32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsFloat32(left) > AsFloat32(right)));
                    break;
                }
                case Opcodes.CmpGeF32: // CMP_GE_F32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsFloat32(left) >= AsFloat32(right)));
                    break;
                }

                // ── Logical ──

                case Opcodes.AndBool: // AND_BOOL
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsBool(left) && AsBool(right)));
                    break;
                }
                case Opcodes.OrBool: // OR_BOOL
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsBool(left) || AsBool(right)));
                    break;
                }
                case Opcodes.NotBool: // NOT_BOOL
                {
                    var val = frame.Pop();
                    frame.Push(new TsBoolValue(!AsBool(val)));
                    break;
                }

                case Opcodes.CmpEqAny: // CMP_EQ_ANY
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(GenericEquals(left, right)));
                    break;
                }
                case Opcodes.CmpNeAny: // CMP_NE_ANY
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(!GenericEquals(left, right)));
                    break;
                }
                case Opcodes.CmpStrictEqAny: // CMP_STRICT_EQ_ANY
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(StrictEquals(left, right)));
                    break;
                }
                case Opcodes.CmpStrictNeAny: // CMP_STRICT_NE_ANY
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(!StrictEquals(left, right)));
                    break;
                }
                case Opcodes.PowF64: // POW_F64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromFloat64(Math.Pow(AsFloat64(left), AsFloat64(right))));
                    break;
                }
                case Opcodes.TypeOf: // TYPEOF
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromString(val switch
                    {
                        TsStringValue => "string",
                        TsBoolValue => "boolean",
                        TsUInt64Value or TsBigIntValue => "bigint",
                        TsInt32Value or TsInt64Value or TsFloat32Value or
                        TsFloat64Value or TsDecimalValue => "number",
                        TsFunctionValue => "function",
                        TsNull => "object",
                        TsVoid => "undefined",
                        _ => "object"
                    }));
                    break;
                }
                case Opcodes.DeleteOwnField:
                case Opcodes.DeleteField: // DELETE_FIELD
                {
                    int fieldIdx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var fieldName = strings[fieldIdx];
                    var obj = frame.Pop();
                    if (obj is TsNull or TsVoid) throw NullishDeleteError();
                    if (op == Opcodes.DeleteOwnField &&
                        obj is TsObjectValue literal && CanUseOrdinaryIndexReceiver(literal, module, ctx))
                    {
                        literal.Value.RemoveField(fieldName, ctx);
                        frame.Push(new TsBoolValue(true));
                        break;
                    }
                    if (obj is TsArrayValue { Value.IsTemplateFrozen: true } template)
                    {
                        frame.Push(DeleteTemplateProperty(template.Value, fieldName));
                        break;
                    }
                    if (obj is TsRegexValue regex)
                    {
                        frame.Push(TsValue.FromBool(NativeRegex.DeleteProperty(regex, fieldName)));
                        break;
                    }
                    bool deleted = obj is TsSetValue && fieldName == "size";
                    if (obj is TsMapValue map)
                    {
                        NativeMap.DeleteProperty(map, fieldName);
                        deleted = true;
                    }
                    if (obj is TsObjectValue { Value.NativeStringBacking: not null } box)
                    {
                        frame.Push(NativeString.DeleteBox(box.Value, fieldName));
                        break;
                    }
                    if (obj is TsObjectValue objVal)
                        deleted = objVal.Value.RemoveField(fieldName, ctx) || objVal.Value.NativeDateTimestamp.HasValue;
                    frame.Push(new TsBoolValue(deleted));
                    break;
                }
                case Opcodes.DeleteOwnIndex:
                case Opcodes.DeleteIndex: // DELETE_INDEX
                {
                    var indexVal = frame.Pop();
                    var obj = frame.Pop();
                    if (obj is TsNull or TsVoid) throw NullishDeleteError();
                    if (op == Opcodes.DeleteOwnIndex &&
                        obj is TsObjectValue literal && CanUseOrdinaryIndexReceiver(literal, module, ctx))
                    {
                        // Operands are already evaluated. Do not convert a key until
                        // both the live receiver and this specific key are admitted.
                        if (IsMathPrimitive(indexVal))
                        {
                            using var conversion = NativeString.Conversion.Create(ctx,
                                static (_, _) => false, static (_, _) => throw new InvalidOperationException());
                            literal.Value.RemoveField(conversion.ToText(indexVal), ctx);
                            frame.Push(new TsBoolValue(true));
                            break;
                        }
                        if (indexVal is TsObjectValue key && IsOrdinaryIndexLiteral(key, module, ctx))
                        {
                            using var conversion = NewOrdinaryIndexConversion(key, module, ctx, frame);
                            literal.Value.RemoveField(conversion.ToText(key), ctx);
                            frame.Push(new TsBoolValue(true));
                            break;
                        }
                    }
                    if (obj is TsArrayValue { Value.IsTemplateFrozen: true } template)
                    {
                        frame.Push(DeleteTemplateProperty(template.Value, TemplatePropertyKey(indexVal)));
                        break;
                    }
                    if (obj is TsRegexValue regex)
                    {
                        // The existing RegExp delete route accepts raw string selectors only.
                        frame.Push(TsValue.FromBool(indexVal is TsStringValue keyText &&
                            NativeRegex.DeleteProperty(regex, keyText.Value)));
                        break;
                    }
                    bool deleted = false;
                    if (obj is TsArrayValue arrVal && indexVal is TsInt32Value idx)
                    {
                        int i = idx.Value;
                        if (i >= 0 && i < arrVal.Value.Count && !arrVal.Value.IsHole(i))
                        {
                            arrVal.Value.ChargeGrowthTo(ctx.Heap);
                            arrVal.Value.DeleteAt(i);
                            deleted = true;
                        }
                    }
                    else if (obj is TsObjectValue { Value.NativeStringBacking: not null } box)
                    {
                        frame.Push(NativeString.DeleteBox(box.Value, StringBoxPropertyKey(indexVal)));
                        break;
                    }
                    else if (obj is TsObjectValue { Value.NativeDateTimestamp: not null } date)
                    {
                        date.Value.Fields.Remove(ToPropertyKey(indexVal)); // branded Date: never enumerated through Fields
                        deleted = true;
                    }
                    else if (obj is TsMapValue mapVal)
                    {
                        deleted = NativeMap.IsSizeKey(indexVal) || mapVal.Value.Remove(indexVal);
                    }
                    else if (obj is TsSetValue)
                    {
                        deleted = NativeSet.IsSizeKey(indexVal);
                    }
                    frame.Push(new TsBoolValue(deleted));
                    break;
                }

                // ── I64 bitwise ──

                case Opcodes.AndI64: // AND_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(TsValue.FromBigInt(NumericOps.BigOf(left) & NumericOps.BigOf(right))); break; }
                    frame.Push(TsValue.FromInt64(AsInt64(left) & AsInt64(right)));
                    break;
                }
                case Opcodes.OrI64: // OR_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(TsValue.FromBigInt(NumericOps.BigOf(left) | NumericOps.BigOf(right))); break; }
                    frame.Push(TsValue.FromInt64(AsInt64(left) | AsInt64(right)));
                    break;
                }
                case Opcodes.XorI64: // XOR_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(TsValue.FromBigInt(NumericOps.BigOf(left) ^ NumericOps.BigOf(right))); break; }
                    frame.Push(TsValue.FromInt64(AsInt64(left) ^ AsInt64(right)));
                    break;
                }
                case Opcodes.NotI64: // NOT_I64
                {
                    var val = frame.Pop();
                    if (NumericOps.IsBig(val)) { frame.Push(TsValue.FromBigInt(-NumericOps.BigOf(val) - 1)); break; }
                    frame.Push(TsValue.FromInt64(~AsInt64(val)));
                    break;
                }
                case Opcodes.ShlI32: // SHL_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromInt32(AsInt32Wrap(left) << AsInt32Wrap(right)));
                    break;
                }
                case Opcodes.ShrI32: // SHR_I32
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromInt32(AsInt32Wrap(left) >> AsInt32Wrap(right)));
                    break;
                }
                case Opcodes.ShrU32: // SHR_U32 / JavaScript >>>
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    var shift = AsInt32Wrap(right) & 31;
                    frame.Push(TsValue.FromFloat64((uint)AsInt32Wrap(left) >> shift));
                    break;
                }
                case Opcodes.ShlI64: // SHL_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(TsValue.FromBigInt(EngineCeilings.Shift(NumericOps.BigOf(left), NumericOps.BigOf(right), left: true))); break; }
                    frame.Push(TsValue.FromInt64(AsInt64(left) << AsInt32(right)));
                    break;
                }
                case Opcodes.ShrI64: // SHR_I64
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    if (NumericOps.IsBig(left) || NumericOps.IsBig(right)) { frame.Push(TsValue.FromBigInt(EngineCeilings.Shift(NumericOps.BigOf(left), NumericOps.BigOf(right), left: false))); break; }
                    frame.Push(TsValue.FromInt64(AsInt64(left) >> AsInt32(right)));
                    break;
                }

                // ── Control flow ──

                case Opcodes.Branch: // BRANCH
                {
                    int target = ReadInt32(bytecode, ref frame.InstructionPointer);
                    frame.InstructionPointer = target;
                    break;
                }
                case Opcodes.BranchTrue: // BRANCH_TRUE
                {
                    int target = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var cond = frame.Pop();
                    if (AsBool(cond))
                        frame.InstructionPointer = target;
                    break;
                }
                case Opcodes.BranchFalse: // BRANCH_FALSE
                {
                    int target = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var cond = frame.Pop();
                    if (!AsBool(cond))
                        frame.InstructionPointer = target;
                    break;
                }

                // ── Functions ──

                case Opcodes.Call: // CALL
                {
                    int funcIdx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    int argCount = ReadInt32(bytecode, ref frame.InstructionPointer);

                    var calleeName = strings[funcIdx];
                    // RT-58 fast path: same semantics as the Tdz:: Builtins entries (fixed arity is verified), without
                    // the intrinsic dispatch chain below and the argument array.
                    if (calleeName.Length >= 12 && calleeName[0] == 'T' && calleeName[3] == ':')
                    {
                        if (calleeName == TypeSharp.IR.TdzOperand.Uninit)
                        {
                            frame.Push(TsVoid.Uninitialized(((TsStringValue)frame.Pop()).Value));
                            break;
                        }
                        if (calleeName == TypeSharp.IR.TdzOperand.Check)
                        {
                            frame.Pop();
                            var tdzValue = frame.Pop();
                            if (tdzValue is TsVoid { TdzName: { } uninitialised }) throw Builtins.TdzError(uninitialised);
                            frame.Push(tdzValue);
                            break;
                        }
                    }
                    // RT-97: the member constants that run on every read or call of a member skip the chain below.
                    if (calleeName.Length > 0 && calleeName[0] == '\u0001' &&
                        frame.Function.MemberOperandAt(funcIdx) is { Kind: not MemberOperandKind.Other } member)
                    {
                        if (member.Kind == MemberOperandKind.MethodValue)
                        {
                            var declared = frame.Pop();
                            var target = frame.Pop();
                            frame.Push(ReadMethodValue(member.Member, target, declared, module, ctx, frame));
                            break;
                        }
                        if ((member.Kind == MemberOperandKind.Apply
                                ? EnterApply(calleeName, argCount, module, ctx, frame)
                                : ReadInterfaceMember(member, argCount, module, ctx, frame)) is not { } entered)
                            break;
                        frame = entered;
                        bytecode = frame.Function.Instructions;
                        strings = frame.Function.StringConstants;
                        continue;
                    }
                    if (calleeName == BytecodeModule.NativePromiseResolveCallOperand)
                    {
                        if (argCount is not (0 or 1))
                            throw new InvalidOperationException("Invalid native Promise resolve call arity");
                        ctx.CheckCancellation();
                        frame.Push(NativePromiseStatics.Resolve(argCount == 0 ? TsValue.Void : frame.Pop(), module, ctx));
                        break;
                    }

                    // Compiler-proven intrinsic calls select their canonical value. Legacy
                    // bare BigInt calls may also name a managed declaration.
                    bool managedBigInt = calleeName == "BigInt" && module.FunctionIndex.ContainsKey(calleeName);

                    if (calleeName == TextEncoderOperand.Encode)
                    {
                        var argument = argCount == 2 ? frame.Pop() : null;
                        frame.Push(NativeTextEncoder.Encode(this, ctx, frame.Pop(), argument));
                    }
                    else if (calleeName == BytecodeModule.NativeBigIntCallOperand)
                    {
                        var values = new TsValue[argCount];
                        for (int i = argCount - 1; i >= 0; i--) values[i] = frame.Pop();
                        frame.Push(InvokeBigInt(NativeBigInt.Root, values, module, ctx, frame));
                    }
                    else if (ResolveArrayRelative(calleeName, direct: true) is { } arrayRelative)
                    {
                        var args = new TsValue[argCount];
                        for (int i = argCount - 1; i >= 0; i--)
                            args[i] = frame.Pop();
                        frame.Push(InvokeArrayRelative(arrayRelative, args, module, ctx, frame));
                    }
                    else if (ResolveArrayCopyOperand(calleeName) is { } arrayCopy)
                    {
                        var args = new TsValue[argCount];
                        for (int i = argCount - 1; i >= 0; i--)
                            args[i] = frame.Pop();
                        frame.Push(InvokeArrayCopy(arrayCopy, args, module, ctx, frame));
                    }
                    else if (calleeName is NativeMap.IsReceiver or NativeMap.IsErasedMember or
                        NativeMap.ReadErasedMember or NativeMap.WriteErasedMember or
                        NativeMap.DeleteErasedMember or NativeMap.InvokeMemberReference)
                    {
                        frame.Push(ExecuteMapMemberOperation(calleeName, argCount, module, ctx, frame));
                    }
                    else if (calleeName == DateMemberOperand.Select)
                    {
                        var key = frame.Pop();
                        frame.Push(new TsBoolValue(NativeDate.IsMutatorMember(frame.Pop(), key)));
                    }
                    else if (calleeName is DateMemberOperand.SelectBare or DateMemberOperand.SelectValue)
                    {
                        var key = frame.Pop();
                        var receiver = frame.Pop();
                        frame.Push(new TsBoolValue(NativeDate.IsMutatorMember(receiver, key) ||
                            IsDateLocalCall(receiver, key, calleeName == DateMemberOperand.SelectValue, module)));
                    }
                    else if (calleeName == DateMemberOperand.InvokeSelected)
                    {
                        var positional = ToArgumentArray(frame.Pop(), ctx);
                        var selected = frame.Pop();
                        var receiver = frame.Pop();
                        // Existing mutators and strict own-callable dispatch
                        // still require proven allocation. A legacy receiver
                        // may reach here only with a selected canonical local read.
                        if (NativeDate.GetIntrinsicMethod(selected) is not { IsLocal: true })
                            NativeDate.RequireMutatorReceiver(receiver);
                        frame.Push(InvokeCallable(NativeDate.RequireOwnCallable(selected), positional, module, ctx, frame, receiver));
                    }
                    else if (calleeName == DateMemberOperand.Invoke)
                    {
                        var positional = ToArgumentArray(frame.Pop(), ctx);
                        var selected = frame.Pop();
                        var receiver = frame.Pop();
                        // This adapter never re-reads the property. A managed
                        // own callable receives the actual invocation receiver,
                        // not a prepended argument or a detached legacy frame.
                        NativeDate.RequireMutatorReceiver(receiver);
                        frame.Push(InvokeCallable(NativeDate.RequireOwnCallable(selected), positional, module, ctx, frame, receiver));
                    }
                    else if (calleeName == TypeSharp.IR.BigIntValueOperand.CanSelect)
                    {
                        var key = frame.Pop();
                        var receiver = frame.Pop();
                        var selects = key is TsStringValue name && TypeSharp.IR.BigIntValueOperand.IsSelector(name.Value) &&
                            (NativeBigInt.Read(receiver, name.Value) != null ||
                             receiver is TsObjectValue obj && obj.Value.Fields.ContainsKey(name.Value));
                        frame.Push(new TsBoolValue(selects));
                    }
                    else if (calleeName == TypeSharp.IR.BigIntValueOperand.Invoke)
                    {
                        var positional = ToArgumentArray(frame.Pop(), ctx);
                        var selected = frame.Pop();
                        var receiver = frame.Pop();
                        if (selected is not TsFunctionValue)
                            throw Builtins.BigIntError("TypeError", "BigInt member is not callable");
                        frame.Push(InvokeCallable(selected, positional, module, ctx, frame, receiver));
                    }
                    else if (calleeName == NativeString.IsBox)
                    {
                        frame.Push(new TsBoolValue(IsLiveStringBox(frame.Pop(), ctx)));
                    }
                    else if (calleeName == NativeString.ConstructBox)
                    {
                        var packed = frame.Pop();
                        var root = frame.Pop();
                        if (ctx.IsDisposed || !ReferenceEquals(root, NativeString.Root) || packed is not TsArrayValue)
                            throw NativeString.ReceiverError();
                        var backing = (TsStringValue)InvokeStringValue(ToArgumentArray(packed, ctx), module, ctx, frame);
                        NativeString.Conversion.CheckActiveSpace(ctx, 192 + 2L * backing.Value.Length);
                        frame.Push(TsValue.FromObject(ctx.Heap.AllocateNativeString(backing, ctx.MathIdentity)));
                    }
                    else if (calleeName == NativeRegex.ReadTypedTestReference)
                    {
                        if (argCount != 1)
                            throw new InvalidOperationException("RegExp typed reference requires one operand");
                        frame.Push(NativeRegex.ReadTypedReference(frame.Pop()));
                    }
                    else if (calleeName is NativeSet.InvokeMemberReference or NativeRegex.InvokeMemberReference or NativeString.InvokeMemberReference)
                    {
                        if (argCount != 3)
                            throw new InvalidOperationException(calleeName switch
                            {
                                NativeSet.InvokeMemberReference => "Set member-reference call requires three operands",
                                NativeRegex.InvokeMemberReference => "RegExp member-reference call requires three operands",
                                _ => "String member-reference call requires three operands",
                            });
                        var positional = ToArgumentArray(frame.Pop(), ctx);
                        var callable = frame.Pop();
                        var receiver = frame.Pop();
                        if (calleeName == NativeString.InvokeMemberReference && IsLiveStringBox(receiver, ctx))
                        {
                            if (callable is not TsFunctionValue)
                                throw Builtins.ArrayScriptError("TypeError", "String member is not callable");
                            frame.Push(InvokeCallable(callable, positional, module, ctx, frame, receiver));
                            break;
                        }
                        var invocationReceiver = (receiver is TsStringValue && NativeString.IsIntrinsicReference(callable))
                            || (calleeName == NativeSet.InvokeMemberReference && receiver is TsSetValue && NativeSet.IsIntrinsicReference(callable))
                            || (calleeName != NativeString.InvokeMemberReference && receiver is TsRegexValue && NativeRegex.IsIntrinsicReference(callable))
                            || (calleeName == NativeSet.InvokeMemberReference && receiver is TsGeneratorValue g
                                && g.Frame?.Function.IsAsync != true && TryGeneratorReference(callable, out _))
                            || (calleeName == NativeSet.InvokeMemberReference &&
                                NativeDate.GetIntrinsicMethod(callable) is { IsMutator: false, IsLocal: false })
                            ? receiver : MethodReceiver(callable, receiver);
                        frame.Push(InvokeCallable(callable, positional, module, ctx, frame, invocationReceiver,
                            generatorMemberReference: calleeName == NativeSet.InvokeMemberReference));
                    }
                    else if (calleeName is PackedArrayConstructorCall or PackedArrayFromCall)
                    {
                        if (argCount != 1)
                            throw new InvalidOperationException("Packed native Array call requires one operand");
                        var positional = ToArgumentArray(frame.Pop(), ctx);
                        if (calleeName == PackedArrayFromCall)
                            frame.Push(ExecuteHigherOrderIntrinsic("Array::from", positional, module, ctx, frame));
                        else if (Builtins.TryGet("Array::ctor", out var arrayConstructor))
                            frame.Push(arrayConstructor(positional));
                        else
                            throw new InvalidOperationException("Native Array constructor was not registered");
                    }
                    else if (HigherOrderIntrinsics.Contains(calleeName))
                    {
                        var intrinsicArgs = new TsValue[argCount];
                        for (int i = argCount - 1; i >= 0; i--)
                            intrinsicArgs[i] = frame.Pop();
                        frame.Push(ExecuteHigherOrderIntrinsic(calleeName, intrinsicArgs, module, ctx, frame));
                    }
                    else if (calleeName.Length > 0 && calleeName[0] == '\u0001' && MethodOperand.IsVirtual(calleeName))
                    {
                        if (EnterBodylessCall(calleeName, argCount, module, ctx, frame) is not { } entered)
                            break;
                        frame = entered;
                        bytecode = frame.Function.Instructions;
                        strings = frame.Function.StringConstants;
                        continue;
                    }
                    else if (!managedBigInt && Builtins.TryGet(calleeName, out var builtin))
                    {
                        var builtinArgs = new TsValue[argCount];
                        for (int i = argCount - 1; i >= 0; i--)
                            builtinArgs[i] = frame.Pop();
                        if (!ctx.IsDisposed && calleeName == "String" &&
                            module.IsDirectStringCall(frame.Function, instructionOffset))
                        {
                            frame.Push(InvokeStringValue(builtinArgs, module, ctx, frame));
                            break;
                        }
                        // Only this genuine direct CALL, not the legacy qualified virtual
                        // or callable-table routes, can select contextual Array search.
                        if (builtinArgs.Length > 0 && builtinArgs[0] is TsArrayValue searchArray &&
                            ResolveArraySearch(calleeName, direct: true) is { } arraySearch)
                        {
                            frame.Push(InvokeArraySearch(searchArray.Value, arraySearch, builtinArgs, module, ctx, frame));
                            break;
                        }
                        if (builtinArgs.Length > 0 && builtinArgs[0] is TsArrayValue rangeReceiver &&
                            ResolveArrayRange(calleeName, direct: true) is { } arrayRange)
                        {
                            frame.Push(InvokeArrayRange(rangeReceiver, arrayRange, builtinArgs, module, ctx, frame));
                            break;
                        }
                        var numberSite = module.GetNumberCallKind(frame.Function, instructionOffset);
                        frame.Push(!ctx.IsDisposed && (numberSite is NumberSiteKind.CallNumber or NumberSiteKind.ParseInt or NumberSiteKind.ParseFloat) &&
                            string.Equals(BytecodeVerifier.NumberSiteSelector(numberSite), calleeName, StringComparison.Ordinal)
                            ? InvokeNumberBuiltin(numberSite, builtinArgs, module, ctx, frame)
                            : InvokeSelectedBuiltin(calleeName, builtin, builtinArgs, module, ctx, frame, typedOperands: true));
                    }
                    else if (!managedBigInt && TryGetHostFunction(calleeName, out var hostFunc))
                    {
                        var hostArgs = new TsValue[argCount];
                        for (int i = argCount - 1; i >= 0; i--)
                            hostArgs[i] = frame.Pop();
                        var result = InvokeRegisteredHost(hostFunc, calleeName, hostArgs);
                        frame.Push(result ?? TsValue.Null);
                    }
                    else if (TryResolveCachedCallee(frame.Function, instructionOffset, calleeName, module, out int calleeIdx))
                    {
                        var directArgs = new TsValue[argCount];
                        for (int i = argCount - 1; i >= 0; i--)
                            directArgs[i] = frame.Pop();
                        if (calleeName[0] == '\u0001')
                            directArgs = SpreadSuperArguments(calleeName, directArgs, ctx);
                        // RT-87: a typed accessor call on an instance of a subclass that redeclares it.
                        if (module.Accessors.Overridden is { } overridden && overridden[calleeIdx] is { } declared &&
                            argCount > 0 && module.Accessors.TryOverride(declared, calleeIdx, directArgs[0], out int redirected))
                        {
                            if (redirected < 0)
                            {
                                if (!declared.Getter)
                                    throw GetterOnlyError(directArgs[0], declared.Key);
                                frame.Push(TsValue.Void);
                                break;
                            }
                            calleeIdx = redirected;
                        }
                        // RT-97: a typed method call on an instance of a subclass that overrides it.
                        else if (module.Methods.Overridden is { } methods)
                        {
                            // RT-97: a typed method call on an object whose field redeclares the method.
                            if (methods[calleeIdx] is { RedeclaredAsField: true } hidden && calleeName[0] != '\u0001' &&
                                directArgs is [TsObjectValue { Value: { IsScriptInstance: true } holder }, ..] &&
                                holder.Fields.TryGetValue(hidden.Name, out var shadowing) &&
                                module.Methods.VouchesForFields(holder.TypeName))
                            {
                                if (EnterOwnMember(shadowing, hidden.Name, directArgs, module, ctx, frame) is not { } own)
                                    break;
                                frame = own;
                                bytecode = frame.Function.Instructions;
                                strings = frame.Function.StringConstants;
                                continue;
                            }
                            calleeIdx = SelectOverride(calleeIdx, calleeName, directArgs, module);
                        }
                        var calleeFunc = module.Functions[calleeIdx];
                        _profile.RecordCall(module.Name, calleeFunc.Name);
                        var newFrame = CreateCallFrame(calleeFunc, frame, directArgs, ctx);

                        if (calleeFunc.IsGenerator)
                        {
                            frame.Push(new TsGeneratorValue(module, newFrame));
                            break;
                        }

                        PushInlineFrame(ctx, newFrame);
                        frame = newFrame;
                        bytecode = frame.Function.Instructions;
                        strings = frame.Function.StringConstants;
                        continue;
                    }
                    else if (calleeName.Length > 0 && calleeName[0] == '\u0001' && MethodOperand.IsSpreadSuper(calleeName))
                    {
                        var superArgs = new TsValue[argCount];
                        for (int i = argCount - 1; i >= 0; i--)
                            superArgs[i] = frame.Pop();
                        frame.Push(InvokeSpreadSuperWithoutFunction(calleeName, superArgs, module, ctx));
                    }
                    else if (MethodOperand.IsSuper(calleeName))
                    {
                        var superArgs = new TsValue[argCount];
                        for (int i = argCount - 1; i >= 0; i--)
                            superArgs[i] = frame.Pop();
                        frame.Push(InvokeSuperWithoutFunction(calleeName, superArgs, module));
                    }
                    else if (IsSuperOfClassesWithoutConstructor(calleeName, module))
                    {
                        for (int i = 0; i < argCount; i++) frame.Pop();
                        frame.Push(TsValue.Void);
                    }
                    else
                    {
                        throw new InvalidOperationException($"Function '{calleeName}' not found");
                    }
                    break;
                }

                case Opcodes.LoadFunc: // LOAD_FUNC
                {
                    int nameIdx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var name = strings[nameIdx];
                    if (!ctx.IsDisposed && module.TypedDotTags is { } dot &&
                        ReferenceEquals(frame.TypedDotGetterImage, dot.ImageIdentity) &&
                        dot.AtLoad(frame.Function, instructionOffset) is { } dotTarget)
                    {
                        ctx.Heap.AccountStringMetadata(3 * IntPtr.Size);
                        frame.Push(new TsFunctionValue(dotTarget.Name)
                        {
                            TypedDotCallable = (ctx.TypedDotContextIdentity, dot.ImageIdentity, dotTarget.TaggedCallableIdentity)
                        });
                        break;
                    }
                    var provedTarget = ctx.IsDisposed ? null : module.TaggedReferences?.AtLoad(frame.Function, instructionOffset);
                    // RT-97: a typed read of a method that the receiver's class answers needs no declared one.
                    if (provedTarget == null && TryFuseMethodValue(bytecode, strings, module, ctx, frame))
                        break;
                    if (frame.IsTaggedGetterLookup && provedTarget != null)
                    {
                        // Only this proof-backed getter frame may override a
                        // colliding native display name. Ordinary member loads
                        // remain on their original dispatch.
                        ctx.Heap.AccountStringMetadata(2 * IntPtr.Size);
                        frame.Push(new TsFunctionValue(provedTarget.Name)
                        {
                            TaggedTarget = provedTarget.TaggedCallableIdentity,
                            TaggedRealm = _taggedRealm
                        });
                        break;
                    }
                    var reference = name == BytecodeModule.NativeBigIntValueOperand ||
                        name == "BigInt" && !module.FunctionIndex.ContainsKey(name)
                        ? NativeBigInt.Root : name == BytecodeModule.NativeStringValueOperand
                        ? NativeString.Root : NativeDate.GetStaticReference(name) ?? NativeSet.GetReference(name) ?? NativeString.GetReference(name) ?? NativeMap.GetReference(name);
                    if (reference == null)
                    {
                        reference = NewStringTrackableCallable(name, null, module, ctx, closure: false);
                        if (provedTarget is { } target)
                        {
                            ctx.Heap.AccountStringMetadata(2 * IntPtr.Size);
                            reference.TaggedTarget = target.TaggedCallableIdentity;
                            reference.TaggedRealm = _taggedRealm;
                        }
                        if (module.GetNumberCallKind(frame.Function, instructionOffset) == NumberSiteKind.LoadNumber &&
                            name == "Number" && Builtins.TryGet(name, out _))
                            ctx.RememberNumberReference(reference, module.NumberIdentity);
                    }
                    frame.Push(reference);
                    break;
                }

                case Opcodes.MakeClosure: // MAKE_CLOSURE
                {
                    int nameIdx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    int captureCount = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var captured = new TsValue[captureCount];
                    for (int i = captureCount - 1; i >= 0; i--)
                        captured[i] = frame.Pop();
                    frame.Push(NewStringTrackableCallable(strings[nameIdx], captured, module, ctx, closure: true));
                    break;
                }

                case Opcodes.CallTemplateValue:
                case Opcodes.CallDynamic: // CALL_DYNAMIC
                {
                    int argCount = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var dynArgs = new TsValue[argCount];
                    for (int i = argCount - 1; i >= 0; i--)
                        dynArgs[i] = frame.Pop();
                    var calleeValue = frame.Pop();

                    if (op == Opcodes.CallTemplateValue &&
                        (calleeValue is not TsFunctionValue tagged || tagged.FunctionName.EndsWith("::.ctor", StringComparison.Ordinal)))
                        throw Builtins.ArrayScriptError("TypeError", "Template tag is not callable");

                    if (calleeValue is not TsFunctionValue) throw NotAFunctionError(calleeValue);
                    frame.Push(InvokeCallableCore(calleeValue, dynArgs, module, ctx, frame, null, false, ordinaryDynamic: true));
                    break;
                }

                case Opcodes.CallDynamicArray:
                {
                    var argumentArray = frame.Pop();
                    var calleeValue = frame.Pop();
                    if (calleeValue is not TsFunctionValue) throw NotAFunctionError(calleeValue);
                    frame.Push(InvokeCallable(calleeValue, ToArgumentArray(argumentArray, ctx), module, ctx, frame));
                    break;
                }

                case Opcodes.CallHost: // CALL_HOST
                {
                    int funcIdx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    int argCount = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var hostName = strings[funcIdx];
                    var hostArgs = new TsValue[argCount];
                    for (int i = argCount - 1; i >= 0; i--)
                        hostArgs[i] = frame.Pop();
                    if (TryGetHostFunction(hostName, out var hostFunc))
                    {
                        var result = InvokeRegisteredHost(hostFunc, hostName, hostArgs);
                        frame.Push(result ?? TsValue.Null);
                    }
                    else
                    {
                        frame.Push(TsValue.Null);
                    }
                    break;
                }

                case Opcodes.GCallMember:
                {
                    var positional = ToArgumentArray(frame.Pop(), ctx);
                    var callable = frame.Pop();
                    var receiver = frame.Pop();
                    var intrinsicReceiver = receiver is TsGeneratorValue native && native.Frame?.Function.IsAsync != true
                        && TryGeneratorReference(callable, out _) ? receiver : MethodReceiver(callable, receiver);
                    frame.Push(InvokeCallable(callable, positional, module, ctx, frame, intrinsicReceiver, generatorMemberReference: true));
                    break;
                }

                case Opcodes.GStart:
                    break;
                case Opcodes.GBlock:
                    frame.InstructionPointer += 8;
                    break;
                case Opcodes.GEnter:
                {
                    int catchOffset = ReadInt32(bytecode, ref frame.InstructionPointer);
                    int finallyOffset = ReadInt32(bytecode, ref frame.InstructionPointer);
                    (frame.GeneratorRegions ??= new()).Push(new(instructionOffset, catchOffset, finallyOffset, frame.StackPointer));
                    break;
                }
                case Opcodes.GTransfer:
                {
                    int target = ReadInt32(bytecode, ref frame.InstructionPointer);
                    int exits = ReadInt32(bytecode, ref frame.InstructionPointer);
                    if (ContinueGeneratorCompletion(frame, new(GeneratorCompletionKind.Jump, TsValue.Void, target, exits), out var result))
                        break;
                    return result;
                }
                case Opcodes.GReturn:
                {
                    if (ContinueGeneratorCompletion(frame, new(GeneratorCompletionKind.Return, frame.Pop()), out var result))
                        break;
                    return result;
                }
                case Opcodes.GEndFinally:
                {
                    var region = frame.GeneratorRegions!.Pop();
                    var completion = region.Pending ?? throw new InvalidOperationException("Missing generator completion");
                    if (ContinueGeneratorCompletion(frame, completion, out var result))
                        break;
                    if (completion.Kind == GeneratorCompletionKind.Throw)
                        throw new TsThrownException(completion.Value);
                    return result;
                }

                case Opcodes.Return: // RETURN
                {
                    var returned = frame.Pop();
                    if (!frame.IsInline)
                        return returned;
                    frame = ReturnToInlineCaller(ctx, frame, returned);
                    bytecode = frame.Function.Instructions;
                    strings = frame.Function.StringConstants;
                    continue;
                }
                case Opcodes.ReturnVoid: // RETURN_VOID
                {
                    if (!frame.IsInline)
                        return null;
                    frame = ReturnToInlineCaller(ctx, frame, null);
                    bytecode = frame.Function.Instructions;
                    strings = frame.Function.StringConstants;
                    continue;
                }

                case Opcodes.Yield:
                {
                    throw new TsGeneratorYieldException(frame.Pop());
                }

                case Opcodes.CallVirt: // CALL_VIRT
                {
                    int funcIdx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    int argCount = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var operand = strings[funcIdx];
                    var lateDateSelector = DateMemberOperand.LateSelector(operand);
                    var calleeName = lateDateSelector ?? operand;
                    var callArgs = new TsValue[argCount];
                    for (int i = argCount - 1; i >= 0; i--)
                        callArgs[i] = frame.Pop();
                    // RT-55 stage 2: a member call on a null/undefined receiver is a script TypeError.
                    if (callArgs.Length > 0 && callArgs[0] is TsNull or TsVoid)
                        throw NullishCallError(callArgs[0], calleeName);
                    // RT-87: `o.f(...)` where `f` is an accessor of the receiver's class calls the getter's result.
                    if (callArgs.Length > 0 && callArgs[0] is TsObjectValue { Value.HasClassAccessors: true } accessorReceiver &&
                        TryClassAccessor(accessorReceiver, MemberSelector(calleeName), module, out var calledAccessor))
                    {
                        frame.Push(CallAccessorResult(calledAccessor, MemberSelector(calleeName), callArgs, module, ctx, frame));
                        break;
                    }
                    // A bare native Array call must not read or write the managed inline cache.
                    if (callArgs.Length > 0 && callArgs[0] is TsArrayValue &&
                        ResolveArrayRelative(operand, direct: false) is { } arrayRelative)
                    {
                        frame.Push(InvokeArrayRelative(arrayRelative, callArgs, module, ctx, frame));
                        break;
                    }
                    // Only the bare virtual operand and the real native brand select Array copy.
                    // Do this before the managed inline cache, without changing its keys.
                    if (callArgs.Length > 0 && callArgs[0] is TsArrayValue &&
                        ResolveBareArrayCopy(operand) is { } arrayCopy)
                    {
                        frame.Push(InvokeArrayCopy(arrayCopy, callArgs, module, ctx, frame));
                        break;
                    }
                    // Select the bare native search before the managed inline cache;
                    // a branded Array neither reads nor writes that cache entry.
                    if (callArgs.Length > 0 && callArgs[0] is TsArrayValue searchArray &&
                        ResolveArraySearch(operand, direct: false) is { } arraySearch)
                    {
                        frame.Push(InvokeArraySearch(searchArray.Value, arraySearch, callArgs, module, ctx, frame));
                        break;
                    }
                    if (callArgs.Length > 0 && callArgs[0] is TsArrayValue rangeReceiver &&
                        ResolveArrayRange(operand, direct: false) is { } arrayRange)
                    {
                        frame.Push(InvokeArrayRange(rangeReceiver, arrayRange, callArgs, module, ctx, frame));
                        break;
                    }
                    var resolvedName = ResolveVirtualCalleeName(calleeName, callArgs);

                    // Native String selection must not be consumed by a warmed managed site.
                    if ((NativeString.IsMethod(calleeName) ||
                        (callArgs.Length > 0 && callArgs[0] is TsStringValue && NativeString.IsMethod(resolvedName))) &&
                        Builtins.TryGet(resolvedName, out var stringMethod))
                    {
                        frame.Push(InvokeSelectedStringMethod(resolvedName, stringMethod, callArgs, module, ctx, frame));
                        break;
                    }

                    // Do not let a previously cached managed method at this bare
                    // selector consume an actual native RegExp receiver.
                    if (calleeName == "test" && callArgs.Length > 0 && callArgs[0] is TsRegexValue regex)
                    {
                        frame.Push(NativeRegex.Test(regex, callArgs.Length > 1 ? callArgs[1] : TsValue.Void,
                            RegexOwnCall(module, ctx, frame)));
                        break;
                    }

                    if (calleeName == "exec" && callArgs.Length > 0 && callArgs[0] is TsRegexValue execRegex &&
                        NativeRegex.RepresentedFlags(execRegex.Flags))
                    {
                        frame.Push(NativeRegex.Exec(execRegex, callArgs.Length > 1 ? callArgs[1] : TsValue.Void, ctx));
                        break;
                    }

                    // A qualified Set operand selects the native method regardless of
                    // receiver; a bare selector does so only for an actual native Set.
                    if (NativeSet.IsMethod(calleeName) ||
                        (callArgs.Length > 0 && callArgs[0] is TsSetValue && NativeSet.IsMethod(resolvedName)))
                    {
                        frame.Push(InvokeNativeSet(resolvedName, callArgs, module, ctx, frame));
                    }
                    else if (TryInvokeGeneratorMethod(calleeName, callArgs, module, ctx, frame, out var generatorResult))
                    {
                        frame.Push(generatorResult);
                    }
                    else if (TryInvokeNativeDateOwn(resolvedName, callArgs, module, ctx, frame, out var ownDateResult))
                    {
                        frame.Push(ownDateResult);
                    }
                    else if (TryGetVirtualFieldCallable(calleeName, callArgs, out var fieldCallable))
                    {
                        // Only canonical borrowed intrinsics and method values receive the actual
                        // object. Ordinary fields keep their old ABI.
                        var invocationReceiver = NativeDate.GetIntrinsicMethod(fieldCallable) is not null
                            || NativeMap.IsIntrinsicReference(fieldCallable) ? callArgs[0]
                            : MethodReceiver(fieldCallable, callArgs[0]);
                        // The canonical String value and factories use positional-only spans.
                        frame.Push(TryInvokeStringCallable(fieldCallable, callArgs.AsSpan(1), module, ctx, frame, out var stringResult)
                            ? stringResult : InvokeCallable(fieldCallable, callArgs[1..], module, ctx, frame, invocationReceiver));
                    }
                    // The old bare virtual route already carries a genuine receiver.
                    // Qualified legacy calls still select native entry operations directly.
                    else if (callArgs.Length > 0 && callArgs[0] is TsMapValue map &&
                        !calleeName.Contains("::", StringComparison.Ordinal) &&
                        NativeMap.TryReadMember(map, calleeName, out var mapMember))
                    {
                        frame.Push(InvokeMapMember(map, mapMember, callArgs.AsSpan(1).ToArray(), module, ctx, frame));
                    }
                    else if (callArgs.Length > 0 && callArgs[0] is TsMapValue && NativeMap.IsMethod(resolvedName))
                    {
                        frame.Push(InvokeNativeMap(resolvedName, callArgs, module, ctx, frame));
                    }
                    else if (TryResolveMemberCallee(frame.Function, instructionOffset, calleeName, resolvedName,
                        callArgs, module, out int calleeIdx))
                    {
                        var calleeFunc = module.Functions[calleeIdx];
                        _profile.RecordCall(module.Name, calleeFunc.Name);
                        var newFrame = CreateCallFrame(calleeFunc, frame, callArgs, ctx);
                        if (calleeFunc.IsGenerator)
                        {
                            frame.Push(new TsGeneratorValue(module, newFrame));
                            break;
                        }
                        PushInlineFrame(ctx, newFrame);
                        frame = newFrame;
                        bytecode = frame.Function.Instructions;
                        strings = frame.Function.StringConstants;
                        continue;
                    }
                    else if (!NativeSet.IsMethod(resolvedName) && (HigherOrderIntrinsics.Contains(resolvedName)
                        || (resolvedName == calleeName && HigherOrderIntrinsics.Contains(calleeName))))
                    {
                        frame.Push(ExecuteHigherOrderIntrinsic(resolvedName, callArgs, module, ctx, frame));
                    }
                    else if (!NativeSet.IsMethod(resolvedName) && (Builtins.TryGet(resolvedName, out var builtin)
                        || (resolvedName == calleeName && Builtins.TryGet(calleeName, out builtin))))
                    {
                        frame.Push(InvokeSelectedBuiltin(resolvedName, builtin, callArgs, module, ctx, frame, typedOperands: true));
                    }
                    else if (TryGetHostFunction(resolvedName, out var hostFunc)
                        || (resolvedName == calleeName && TryGetHostFunction(calleeName, out hostFunc)))
                    {
                        var result = InvokeRegisteredHost(hostFunc, resolvedName, callArgs);
                        frame.Push(result ?? TsValue.Null);
                    }
                    else if (lateDateSelector != null && callArgs.Length > 0 &&
                        callArgs[0] is TsObjectValue { Value.NativeDateTimestamp: not null } date &&
                        !date.Value.Fields.ContainsKey(lateDateSelector))
                    {
                        frame.Push(NativeDate.LocalReader(lateDateSelector)!.Invoke(date));
                    }
                    else if (callArgs.Length == 1 && callArgs[0] is TsObjectValue errorReceiver &&
                        ErrorMembers.IsErrorObject(errorReceiver.Value) &&
                        (calleeName == "toString" || calleeName.EndsWith("::toString", StringComparison.Ordinal)))
                    {
                        frame.Push(TsValue.FromString(ErrorMembers.Display(errorReceiver.Value)));
                    }
                    else
                    {
                        throw Builtins.ArrayScriptError("TypeError", $"{calleeName} is not a function");
                    }
                    break;
                }

                // ── Object ──

                case Opcodes.NewDeclaredClass:
                {
                    int index = ReadInt32(bytecode, ref frame.InstructionPointer);
                    int argumentCount = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var row = module.DeclaredClasses![index];
                    var obj = ctx.Heap.AllocateObject(row.DisplayName);
                    BrandClassAccessors(obj, module);
                    obj.IsScriptInstance = true;
                    var value = TsValue.FromObject(obj);
                    if (!ctx.IsDisposed)
                    {
                        ctx.Heap.AccountStringMetadata(2 * IntPtr.Size);
                        obj.AttachDeclaredClass(row.Identity, ctx.MathIdentity);
                    }
                    if (row.CtorOrdinal == -1)
                    {
                        for (int i = 0; i < argumentCount; i++) frame.Pop();
                    }
                    else
                    {
                        var args = new TsValue[argumentCount + 1];
                        args[0] = value;
                        for (int i = argumentCount; i >= 1; i--) args[i] = frame.Pop();
                        var target = module.Functions[row.CtorOrdinal];
                        ExecuteManagedFrameRaw(CreateCallFrame(target, frame, args, ctx), module, ctx);
                    }
                    frame.Push(value);
                    break;
                }

                case Opcodes.InstanceOfDeclaredClass:
                {
                    int index = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var value = frame.Pop();
                    frame.Push(TsValue.FromBool(!ctx.IsDisposed && value is TsObjectValue obj &&
                        obj.Value.IsDeclaredClass(module.DeclaredClasses![index].Identity, ctx.MathIdentity)));
                    break;
                }

                case Opcodes.CheckReceiver:
                {
                    // RT-55 stage 3b: receiver guard before a typed instance call or getter. Peeks, never pops; a
                    // no-op when the option is off, so an image compiled with guards still runs leniently.
                    string member = strings[ReadInt32(bytecode, ref frame.InstructionPointer)];
                    if (ctx.ThrowOnNullishRead)
                    {
                        var guarded = frame.Peek();
                        if (guarded is TsNull or TsVoid)
                            throw NullishReadError(guarded, member);
                    }
                    break;
                }

                case Opcodes.InstanceOfClass:
                {
                    // Primitives, null and non-objects (arrays, maps, functions) are never instances.
                    string target = strings[ReadInt32(bytecode, ref frame.InstructionPointer)];
                    var value = frame.Pop();
                    frame.Push(TsValue.FromBool(value is TsObjectValue obj &&
                        (module.ClassLineage?.IsAssignable(obj.Value.TypeName, target) ??
                            ClassLineage.IsAssignableWithoutTable(obj.Value.TypeName, target))));
                    break;
                }

                case Opcodes.NewObject: // NEW_OBJECT
                {
                    int typeIdx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    int argCount = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var typeName = strings[typeIdx];
                    bool ordinaryLiteral = typeName == BytecodeModule.StringObjectLiteralOperand;
                    if (ordinaryLiteral) typeName = "Object"; // retain the stock type/constructor path

                    if (typeName == TextEncoderOperand.Construct)
                    {
                        frame.Push(NativeTextEncoder.Construct(this, ctx));
                        break;
                    }

                    if (typeName == "Uint8Array")
                    {
                        var args = new TsValue[argCount];
                        for (int i = argCount - 1; i >= 0; i--)
                            args[i] = frame.Pop();
                        frame.Push(ConstructUint8Array(args, module, ctx, frame));
                        break;
                    }

                    if (typeName is "Date" or DateMemberOperand.Construct)
                    {
                        // Argument expressions have already run. Date consumes
                        // at most seven inputs; discard the rest from the stack.
                        int used = Math.Min(argCount, 7);
                        for (int i = argCount; i > used; --i)
                            frame.Pop();
                        var args = new TsValue[used];
                        for (int i = used - 1; i >= 0; --i)
                            args[i] = frame.Pop();
                        frame.Push(NativeDate.Construct(ctx, args, DateOwnCall(module, ctx, frame),
                            mutationEligible: typeName == DateMemberOperand.Construct));
                        break;
                    }

                    if (typeName == TypeSharp.IR.UrlSearchParamsOperand.Construct)
                    {
                        var args = new TsValue[argCount];
                        for (int i = argCount - 1; i >= 0; i--)
                            args[i] = frame.Pop();
                        frame.Push(NativeUrlSearchParams.Construct(args, ctx));
                        break;
                    }

                    if (typeName == "Map")
                    {
                        var args = new TsValue[argCount];
                        for (int i = argCount - 1; i >= 0; i--)
                            args[i] = frame.Pop();
                        var map = ctx.Heap.AllocateMap();
                        PopulateMap(map, args, module, ctx, frame);
                        frame.Push(new TsMapValue(map));
                        break;
                    }

                    if (typeName == "Set")
                    {
                        var args = new TsValue[argCount];
                        for (int i = argCount - 1; i >= 0; i--)
                            args[i] = frame.Pop();
                        var set = ctx.Heap.AllocateInterpretedSet();
                        PopulateSet(set, args, module, ctx, frame);
                        frame.Push(new TsSetValue(set));
                        break;
                    }

                    var obj = ctx.Heap.AllocateObject(typeName);
                    obj.IsScriptInstance = !ordinaryLiteral;
                    if (!ordinaryLiteral)
                        BrandClassAccessors(obj, module);

                    // JS-style error objects: constructor argument becomes the
                    // message field so thrown errors surface readable text.
                    if (ErrorMembers.IsBuiltinName(typeName) &&
                        !module.FunctionIndex.ContainsKey($"{typeName}::.ctor"))
                    {
                        // (message, { cause }); `name` is never stored, it is read through the
                        // Error-family fallback so Object.keys / JSON.stringify stay clean.
                        var errorArgs = new TsValue[argCount];
                        for (int i = argCount - 1; i >= 0; i--) errorArgs[i] = frame.Pop();
                        ErrorMembers.Init(obj, argCount > 0 ? errorArgs[0] : TsValue.Void,
                            argCount > 1 ? errorArgs[1] : TsValue.Void);
                        frame.Push(TsValue.FromObject(obj));
                        break;
                    }
                    if (module.ClassLineage is { } lineage && lineage.ErrorBaseOf(typeName) is { } errorBase)
                        obj.ErrorBase = errorBase;

                    if (!ctx.IsDisposed && module.TaggedReferences?.AtAllocation(frame.Function, instructionOffset) is { } allocation)
                    {
                        ctx.Heap.AccountStringMetadata(2 * IntPtr.Size);
                        obj.TaggedAllocation = allocation.Seal;
                        obj.TaggedRealm = _taggedRealm;
                    }
                    obj.Uint8LengthOrigin = module.Uint8LengthOrigins?.GetOrigin(frame.Function, instructionOffset);
                    if (!ctx.IsDisposed)
                    {
                        obj.Uint8SlotOrigin = module.Uint8SlotOrigins?.GetOrigin(frame.Function, instructionOffset);
                        if (ordinaryLiteral || obj.Uint8SlotOrigin != null)
                        {
                            ctx.Heap.AccountStringMetadata(2 * IntPtr.Size);
                            obj.StringAllocationContext = ctx.MathIdentity;
                            if (ordinaryLiteral) obj.StringLiteralImage = module.MathIdentity;
                        }
                    }
                    if (!ctx.IsDisposed && module.TryGetMathHookSite(frame.Function, instructionOffset, out var hooks))
                        obj.AttachMathHooks(new MathObjectHooks(module.MathIdentity, ctx.MathIdentity, hooks.ValueOfFunction, hooks.ToStringFunction));

                    string ctorName = $"{typeName}::.ctor";
                    if (module.FunctionIndex.TryGetValue(ctorName, out int ctorIdx))
                    {
                        var ctorFunc = module.Functions[ctorIdx];
                        var ctorArgs = new TsValue[argCount + 1];
                        ctorArgs[0] = TsValue.FromObject(obj);
                        for (int i = argCount; i >= 1; i--)
                            ctorArgs[i] = frame.Pop();
                        var ctorFrame = CreateCallFrame(ctorFunc, frame, ctorArgs, ctx);

                        ExecuteManagedFrameRaw(ctorFrame, module, ctx);
                    }
                    else
                    {
                        for (int i = 0; i < argCount; i++) frame.Pop();
                        if (ordinaryLiteral && ctx.CanSelectObjectKeys(module))
                            obj.AttachOrdinaryObjectKeys(ctx);
                    }

                    frame.Push(TsValue.FromObject(obj));
                    break;
                }

                case Opcodes.NewArray: // NEW_ARRAY
                {
                    int capacity = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var arr = ctx.Heap.AllocateArray(capacity);
                    for (int i = capacity - 1; i >= 0; i--)
                        arr.SetLiteralSlot(i, frame.Pop());
                    frame.Push(new TsArrayValue(arr));
                    break;
                }

                case Opcodes.ArrayAppend:
                {
                    var value = frame.Pop();
                    var target = frame.Pop();
                    if (target is not TsArrayValue arrayValue)
                        throw new InvalidOperationException("Array append requires an array target");
                    arrayValue.Value.ChargeGrowthTo(ctx.Heap);
                    arrayValue.Value.Add(value);
                    ctx.CheckMemory();
                    break;
                }

                case Opcodes.ArrayAppendSpread:
                {
                    var source = frame.Pop();
                    var target = frame.Pop();
                    if (target is not TsArrayValue arrayValue)
                        throw new InvalidOperationException("Array spread requires an array target");
                    arrayValue.Value.ChargeGrowthTo(ctx.Heap);
                    AppendSpread(arrayValue.Value, source, module, ctx, frame);
                    ctx.CheckMemory();
                    break;
                }

                case Opcodes.IterableValues:
                {
                    var source = frame.Pop();
                    // RT-52: a for...of over an `any` (or Generator/Iterable-annotated) source never reaches this opcode (it uses IterOp).
                    // A generator that still arrives here (typed source smuggled through a cast) is refused rather than drained:
                    // draining would run it before the first body iteration and never call return() on break.
                    if (source is TsGeneratorValue)
                        throw Builtins.ArrayScriptError("TypeError",
                            "for...of over a generator is not supported yet; use [...generator] or Array.from(generator)");
                    frame.Push(new TsArrayValue(MaterializeForOf(source, ctx)));
                    break;
                }

                case Opcodes.IterOp:
                {
                    // RT-52 lazy for...of: 0 open, 1 step, 2 value, 3 close.
                    int iterOp = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var operand = frame.Pop();
                    if (iterOp == 0)
                    {
                        frame.Push(operand is TsGeneratorValue ? operand : new TsGeneratorValue(MaterializeForOf(operand, ctx)));
                        break;
                    }
                    if (operand is not TsGeneratorValue iterator)
                        throw Builtins.ArrayScriptError("TypeError", "for...of iteration cursor expected");
                    switch (iterOp)
                    {
                        case 1:
                        {
                            var step = ResumeGenerator(iterator, module, ctx, frame, GeneratorResume.Next, TsValue.Void) as TsObjectValue
                                ?? throw Builtins.ArrayScriptError("TypeError", "Iterator result is not an object");
                            bool more = step.Value.GetField("done") is not TsBoolValue { Value: true };
                            if (more) iterator.LastValue = step.Value.GetField("value");
                            frame.Push(new TsBoolValue(more));
                            break;
                        }
                        case 2:
                            frame.Push(iterator.LastValue);
                            break;
                        default:
                            if (!iterator.Done && !iterator.Running)
                                ResumeGenerator(iterator, module, ctx, frame, GeneratorResume.Return, TsValue.Void);
                            frame.Push(TsValue.Void);
                            break;
                    }
                    break;
                }

                case Opcodes.NewGenerator:
                {
                    var source = frame.Pop();
                    if (source is not TsArrayValue arrayValue)
                        throw new InvalidOperationException("Generator creation requires an array of yielded values");
                    frame.Push(new TsGeneratorValue(arrayValue.Value));
                    break;
                }

                case Opcodes.LoadOrdinaryIndex:
                case Opcodes.LoadElement: // LOAD_ELEMENT
                {
                    var index = frame.Pop();
                    var target = frame.Pop();
                    if (TryElementAccessor(target, index, module, out var elementName, out var elementRead))
                    {
                        if (elementRead.Getter < 0)
                        {
                            frame.Push(TsValue.Void);
                            break;
                        }
                        frame = EnterAccessor(elementRead.Getter, [target], discard: false, module, ctx, frame);
                        bytecode = frame.Function.Instructions;
                        strings = frame.Function.StringConstants;
                        continue;
                    }
                    if (op == Opcodes.LoadOrdinaryIndex &&
                        TryOrdinaryIndexPair(target, index, module, ctx, out var receiver, out var key))
                    {
                        using var conversion = NewOrdinaryIndexConversion(key, module, ctx, frame);
                        frame.Push(receiver.Value.GetField(conversion.ToText(key)));
                        break;
                    }
                    var element = target switch
                    {
                        TsRegexValue regex => NativeRegex.ReadProperty(regex, NativeRegex.PropertyKey(index, RegexOwnCall(module, ctx, frame))),
                        TsUint8ArrayValue bytes => Uint8ArrayOperations.ReadElement(bytes, index, Uint8ArrayConversion(module, ctx, frame)),
                        TsObjectValue { Value.NativeDateTimestamp: not null } date when index is TsStringValue keyText =>
                            ReadDateLocalProperty(date, keyText.Value, module),
                        // `null[k]` throws in both modes since stage 1; `undefined[k]` follows the option.
                        TsVoid when ctx.ThrowOnNullishRead => throw NullishReadError(target, index),
                        _ => ReadElementValue(target, index)
                    };
                    // RT-97: as LOAD_FIELD, a key no field holds may name a method.
                    if (element is TsVoid && index is TsStringValue memberName && frame.Function.ReadsMethodsByName &&
                        TryReadMethod(target, memberName.Value, module, ctx, out var elementMethod))
                        element = elementMethod;
                    frame.Push(element);
                    break;
                }

                case Opcodes.StoreOrdinaryIndex:
                case Opcodes.StoreElement: // STORE_ELEMENT
                {
                    var value = frame.Pop();
                    var index = frame.Pop();
                    var target = frame.Pop();
                    if (TryElementAccessor(target, index, module, out var storeName, out var elementWrite))
                    {
                        if (elementWrite.Setter < 0)
                            throw GetterOnlyError(target, storeName);
                        frame = EnterAccessor(elementWrite.Setter, [target, value], discard: true, module, ctx, frame);
                        bytecode = frame.Function.Instructions;
                        strings = frame.Function.StringConstants;
                        continue;
                    }
                    if (op == Opcodes.StoreOrdinaryIndex &&
                        TryOrdinaryIndexPair(target, index, module, ctx, out var receiver, out var key))
                    {
                        using var conversion = NewOrdinaryIndexConversion(key, module, ctx, frame);
                        receiver.Value.SetField(conversion.ToText(key), value, ctx);
                        break;
                    }
                    if (target is TsArrayValue arrVal)
                    {
                        arrVal.Value.ChargeGrowthTo(ctx.Heap);
                        JsArrayIndex.Write(arrVal.Value, index, value);
                    }
                    else if (target is TsUint8ArrayValue bytesVal)
                        Uint8ArrayOperations.WriteElement(bytesVal, index, value, Uint8ArrayConversion(module, ctx, frame));
                    else if (target is TsMapValue map)
                    {
                        if (NativeMap.IsSizeKey(index))
                            throw NativeMap.TypeError(NativeMap.ReadonlySizeMessage);
                        map.Value.Set(index, value);
                    }
                    else if (target is TsSetValue && NativeSet.IsSizeKey(index))
                        throw NativeSet.TypeError(NativeSet.ReadonlySizeMessage);
                    else if (target is TsRegexValue regex)
                        NativeRegex.WriteProperty(regex, NativeRegex.PropertyKey(index, RegexOwnCall(module, ctx, frame)), value);
                    else if (target is TsObjectValue { Value.NativeStringBacking: not null } box)
                        NativeString.WriteBox(box.Value, StringBoxPropertyKey(index), value);
                    else if (target is TsObjectValue objectTarget)
                        objectTarget.Value.SetField(ToPropertyKey(index), value, ctx);
                    else if (target is TsNull or TsVoid)
                        throw NullishStoreError(target, NullishStoreKeyText(index));
                    break;
                }

                case Opcodes.EnterTry: // ENTER_TRY
                {
                    int handlerOffset = ReadInt32(bytecode, ref frame.InstructionPointer);
                    frame.TryHandlers ??= new Stack<TryHandler>();
                    frame.TryHandlers.Push(new TryHandler(handlerOffset, frame.StackPointer));
                    break;
                }

                case Opcodes.LeaveTry: // LEAVE_TRY
                {
                    if (frame.TryHandlers is { Count: > 0 })
                        frame.TryHandlers.Pop();
                    break;
                }

                case Opcodes.NewMap: // NEW_MAP
                {
                    var map = ctx.Heap.AllocateMap();
                    frame.Push(new TsMapValue(map));
                    break;
                }

                case Opcodes.Dup: // DUP
                {
                    var val = frame.Peek();
                    frame.Push(val);
                    break;
                }

                case Opcodes.Pop: // POP
                    frame.Pop();
                    break;

                // ── String ──

                case Opcodes.ConcatString: // CONCAT_STRING
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromString(EngineCeilings.Concat(ToJsString(left), ToJsString(right))));
                    break;
                }

                // ── Async ──

                case Opcodes.Await: // AWAIT
                {
                    var val = frame.Pop();
                    frame.Push(AwaitValue(val, ctx));
                    break;
                }

                // ── Exception ──

                case Opcodes.Throw: // THROW
                {
                    var val = frame.Pop();
                    throw new TsThrownException(val);
                }

                // ── Type/Null checks ──

                case Opcodes.TypeCheck: // TYPE_CHECK
                {
                    int typeIdx = ReadInt32(bytecode, ref frame.InstructionPointer);
                    var typeName = strings[typeIdx];
                    var val = frame.Peek();
                    bool match = val switch
                    {
                        TsObjectValue obj => obj.Value.TypeName == typeName,
                        TsUint8ArrayValue => typeName == "Uint8Array" || typeName == "Uint8ClampedArray",
                        TsStringValue => typeName == "string",
                        TsInt32Value => typeName == "int32",
                        TsInt64Value => typeName == "int64",
                        TsUInt64Value => typeName == "uint64" || typeName == "bigint",
                        TsBigIntValue => typeName == "bigint",
                        TsFloat32Value => typeName == "float32",
                        TsFloat64Value => typeName == "float64",
                        TsDecimalValue => typeName == "decimal",
                        TsBoolValue => typeName == "bool",
                        TsNull => false,
                        _ => false
                    };
                    frame.Push(new TsBoolValue(match));
                    break;
                }
                case Opcodes.NullCheck: // NULL_CHECK
                {
                    var val = frame.Peek();
                    frame.Push(new TsBoolValue(val is TsNull or TsVoid));
                    break;
                }

                // ── Decimal arithmetic ──

                case Opcodes.AddDecimal: // ADD_DECIMAL
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromDecimal(AsDecimal(left) + AsDecimal(right)));
                    break;
                }
                case Opcodes.SubDecimal: // SUB_DECIMAL
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromDecimal(AsDecimal(left) - AsDecimal(right)));
                    break;
                }
                case Opcodes.MulDecimal: // MUL_DECIMAL
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(TsValue.FromDecimal(AsDecimal(left) * AsDecimal(right)));
                    break;
                }
                case Opcodes.DivDecimal: // DIV_DECIMAL
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    decimal r = AsDecimal(right);
                    if (r == 0m) throw new InvalidOperationException("Division by zero");
                    frame.Push(TsValue.FromDecimal(AsDecimal(left) / r));
                    break;
                }
                case Opcodes.ModDecimal: // MOD_DECIMAL
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    decimal r = AsDecimal(right);
                    if (r == 0m) throw new InvalidOperationException("Division by zero");
                    frame.Push(TsValue.FromDecimal(AsDecimal(left) % r));
                    break;
                }
                case Opcodes.NegDecimal: // NEG_DECIMAL
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromDecimal(-AsDecimal(val)));
                    break;
                }

                // ── Decimal comparison ──

                case Opcodes.CmpEqDecimal: // CMP_EQ_DECIMAL
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsDecimal(left) == AsDecimal(right)));
                    break;
                }
                case Opcodes.CmpNeDecimal: // CMP_NE_DECIMAL
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsDecimal(left) != AsDecimal(right)));
                    break;
                }
                case Opcodes.CmpLtDecimal: // CMP_LT_DECIMAL
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsDecimal(left) < AsDecimal(right)));
                    break;
                }
                case Opcodes.CmpLeDecimal: // CMP_LE_DECIMAL
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsDecimal(left) <= AsDecimal(right)));
                    break;
                }
                case Opcodes.CmpGtDecimal: // CMP_GT_DECIMAL
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsDecimal(left) > AsDecimal(right)));
                    break;
                }
                case Opcodes.CmpGeDecimal: // CMP_GE_DECIMAL
                {
                    var right = frame.Pop();
                    var left = frame.Pop();
                    frame.Push(new TsBoolValue(AsDecimal(left) >= AsDecimal(right)));
                    break;
                }

                // ── Convert ──

                case Opcodes.ConvI32I64: // CONV_I32_I64
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromInt64(AsInt32(val)));
                    break;
                }
                case Opcodes.ConvI64I32: // CONV_I64_I32
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromInt32((int)AsInt64(val)));
                    break;
                }
                case Opcodes.ConvI32F64: // CONV_I32_F64
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromFloat64(AsInt32(val)));
                    break;
                }
                case Opcodes.ConvF64I32: // CONV_F64_I32
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromInt32(NumericConversion.SaturatingToInt32(AsFloat64(val))));
                    break;
                }
                case Opcodes.ConvI32F32: // CONV_I32_F32
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromFloat32(AsInt32(val)));
                    break;
                }
                case Opcodes.ConvF32I32: // CONV_F32_I32
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromInt32(NumericConversion.SaturatingToInt32(AsFloat32(val))));
                    break;
                }
                case Opcodes.ConvU64I64: // CONV_U64_I64
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromInt64(unchecked((long)AsUInt64(val))));
                    break;
                }
                case Opcodes.ConvI64U64: // CONV_I64_U64
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromUInt64(unchecked((ulong)AsInt64(val))));
                    break;
                }
                case Opcodes.ConvU64F64: // CONV_U64_F64
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromFloat64(AsUInt64(val)));
                    break;
                }
                case Opcodes.ConvF64U64: // CONV_F64_U64
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromUInt64(Convert.ToUInt64(AsFloat64(val))));
                    break;
                }
                case Opcodes.ConvU64I32: // CONV_U64_I32
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromInt32(unchecked((int)AsUInt64(val))));
                    break;
                }
                case Opcodes.ConvI32U64: // CONV_I32_U64
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromUInt64(unchecked((ulong)AsInt32(val))));
                    break;
                }

                case Opcodes.ConvF32F64: // CONV_F32_F64
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromFloat64(AsFloat32(val)));
                    break;
                }
                case Opcodes.ConvF64F32: // CONV_F64_F32
                {
                    var val = frame.Pop();
                    frame.Push(TsValue.FromFloat32((float)AsFloat64(val)));
                    break;
                }

                default:
                    throw new InvalidOperationException($"Unknown opcode: 0x{op:X2}");
            }
        }

        // Falling off the end of a body is an implicit return.
        if (frame.IsInline)
        {
            frame = ReturnToInlineCaller(ctx, frame, null);
            bytecode = frame.Function.Instructions;
            strings = frame.Function.StringConstants;
            goto resume;
        }
        return null;
    }

    private static CallFrame ReturnToInlineCaller(ExecutionContext ctx, CallFrame callee, TsValue? result)
    {
        var finished = FinishFunctionResult(callee.Function, result);
        PopManagedFrame(ctx, callee);
        var caller = callee.Caller ?? throw new InvalidOperationException("VM call stack corruption detected");
        if (!callee.DiscardResult)
            caller.Push(finished);
        return caller;
    }

    // ────────────────────────────────────────────────────────
    //  Value coercion helpers
    // ────────────────────────────────────────────────────────

    private static int AsInt32(TsValue value) => value switch
    {
        TsInt32Value v => v.Value,
        TsInt64Value v => (int)v.Value,
        TsUInt64Value v => unchecked((int)v.Value),
        TsBigIntValue v => (int)v.Value,
        TsFloat32Value v => NumericConversion.SaturatingToInt32(v.Value),
        TsFloat64Value v => NumericConversion.SaturatingToInt32(v.Value),
        TsDecimalValue v => (int)v.Value,
        TsBoolValue v => v.Value ? 1 : 0,
        _ => 0
    };

    // ECMAScript ToInt32 (wraps modulo 2^32). Only the bitwise/shift opcodes use it; index, length and
    // native-argument paths keep the saturating AsInt32 above.
    private static int AsInt32Wrap(TsValue value) => value switch
    {
        TsFloat32Value v => NumericOps.JsToInt32(v.Value),
        TsFloat64Value v => NumericOps.JsToInt32(v.Value),
        _ => AsInt32(value)
    };

    private static long AsInt64(TsValue value) => value switch
    {
        TsInt32Value v => v.Value,
        TsInt64Value v => v.Value,
        TsUInt64Value v => unchecked((long)v.Value),
        TsBigIntValue v => (long)v.Value,
        TsFloat32Value v => NumericConversion.SaturatingToInt64(v.Value),
        TsFloat64Value v => NumericConversion.SaturatingToInt64(v.Value),
        TsDecimalValue v => (long)v.Value,
        _ => 0
    };

    private static ulong AsUInt64(TsValue value) => value switch
    {
        TsInt32Value v => unchecked((ulong)v.Value),
        TsInt64Value v => unchecked((ulong)v.Value),
        TsUInt64Value v => v.Value,
        TsBigIntValue v => (ulong)v.Value,
        TsFloat32Value v => Convert.ToUInt64(v.Value),
        TsFloat64Value v => Convert.ToUInt64(v.Value),
        TsDecimalValue v => Convert.ToUInt64(v.Value),
        _ => 0
    };

    private static float AsFloat32(TsValue value) => value switch
    {
        TsInt32Value v => v.Value,
        TsInt64Value v => v.Value,
        TsUInt64Value v => v.Value,
        TsBigIntValue v => (float)v.Value,
        TsFloat32Value v => v.Value,
        TsFloat64Value v => (float)v.Value,
        TsDecimalValue v => (float)v.Value,
        _ => 0f
    };

    private static double AsFloat64(TsValue value) => value switch
    {
        TsInt32Value v => v.Value,
        TsInt64Value v => v.Value,
        TsUInt64Value v => v.Value,
        TsBigIntValue v => (double)v.Value,
        TsFloat32Value v => v.Value,
        TsFloat64Value v => v.Value,
        TsDecimalValue v => (double)v.Value,
        _ => 0.0
    };

    private static decimal AsDecimal(TsValue value) => value switch
    {
        TsInt32Value v => v.Value,
        TsInt64Value v => v.Value,
        TsUInt64Value v => v.Value,
        TsBigIntValue v => (decimal)v.Value,
        TsFloat32Value v => (decimal)v.Value,
        TsFloat64Value v => (decimal)v.Value,
        TsDecimalValue v => v.Value,
        _ => 0m
    };

    // JS truthiness: 0, NaN, "" and null/undefined are falsy.
    internal static bool AsBool(TsValue value) => value switch
    {
        TsBoolValue v => v.Value,
        TsInt32Value v => v.Value != 0,
        TsInt64Value v => v.Value != 0,
        TsUInt64Value v => v.Value != 0,
        TsBigIntValue v => v.Value != BigInteger.Zero,
        TsFloat32Value v => v.Value != 0f && !float.IsNaN(v.Value),
        TsFloat64Value v => v.Value != 0.0 && !double.IsNaN(v.Value),
        TsDecimalValue v => v.Value != 0m,
        TsStringValue v => v.Value.Length > 0,
        TsNull or TsVoid => false,
        _ => true
    };

    // ────────────────────────────────────────────────────────
    //  Bytecode readers
    // ────────────────────────────────────────────────────────

    private static readonly HashSet<string> HigherOrderIntrinsics = new(StringComparer.Ordinal)
    {
        "Array::map", "Array::filter", "Array::forEach", "Array::reduce",
        "Array::some", "Array::every", "Array::find", "Array::findIndex", "Array::findLast", "Array::findLastIndex",
        "Array::sort", "Array::flatMap", "Array::from", Uint8ArrayOfCall, Uint8ArrayFromCall, "Map::forEach", "Set::forEach", NativeUrlSearchParams.ForEach
    };

    private TsValue ExecuteMapMemberOperation(string name, int arity, BytecodeModule module,
        ExecutionContext ctx, CallFrame frame)
    {
        int expected = name switch
        {
            NativeMap.IsReceiver => 1,
            NativeMap.WriteErasedMember or NativeMap.InvokeMemberReference => 3,
            _ => 2,
        };
        if (arity != expected)
            throw new InvalidOperationException("Unexpected native Map member operand count");

        if (name == NativeMap.IsReceiver) return new TsBoolValue(frame.Pop() is TsMapValue);
        if (name == NativeMap.InvokeMemberReference)
        {
            var args = ToArgumentArray(frame.Pop(), ctx);
            var callable = frame.Pop();
            if (frame.Pop() is not TsMapValue map) throw NativeMap.TypeError("Receiver is not a Map");
            return InvokeMapMember(map, callable, args, module, ctx, frame);
        }

        var value = name == NativeMap.WriteErasedMember ? frame.Pop() : TsValue.Void;
        var key = frame.Pop();
        var receiver = frame.Pop();
        if (name == NativeMap.IsErasedMember) return new TsBoolValue(NativeMap.IsErasedSelector(receiver, key));
        var (owner, field) = NativeMap.RequireErasedSelector(receiver, key);
        if (name == NativeMap.ReadErasedMember) return NativeMap.ReadProperty(owner, field);
        if (name == NativeMap.DeleteErasedMember)
        {
            NativeMap.DeleteProperty(owner, field);
            return new TsBoolValue(true);
        }
        NativeMap.WriteProperty(owner, field, value);
        return TsValue.Void;
    }

    private TsValue InvokeMapMember(TsMapValue map, TsValue selected, TsValue[] positional,
        BytecodeModule module, ExecutionContext ctx, CallFrame frame)
    {
        if (selected is not TsFunctionValue) throw NativeMap.TypeError("Map member is not callable");
        return InvokeCallable(selected, positional, module, ctx, frame, map);
    }

    private TsValue InvokeNativeMap(string name, TsValue[] args, BytecodeModule module,
        ExecutionContext ctx, CallFrame frame)
    {
        if (name == "Map::forEach")
            return ExecuteHigherOrderIntrinsic(name, args, module, ctx, frame);
        if (Builtins.TryGet(name, out var builtin))
            return builtin(args);
        throw new InvalidOperationException($"Unregistered native Map method '{name}'");
    }

    private TsValue InvokeNativeSet(string name, TsValue[] args, BytecodeModule module,
        ExecutionContext ctx, CallFrame frame)
    {
        if (name == NativeSet.ForEach)
            return ExecuteHigherOrderIntrinsic(name, args, module, ctx, frame);
        if (Builtins.TryGet(name, out var builtin))
            return builtin(args);
        throw new InvalidOperationException($"Unregistered native Set method '{name}'");
    }

    private enum SetCallbackKind { Invalid, ClassReference, Callable }

    // Classification follows InvokeCallable without running a callback or
    // accepting an unrelated higher-order selector as a function value.
    private SetCallbackKind ClassifySetCallback(TsFunctionValue callback, BytecodeModule module)
    {
        var name = callback.FunctionName;
        if (name.EndsWith("::.ctor", StringComparison.Ordinal))
            return SetCallbackKind.ClassReference;
        return NativeSet.IsMethod(name) || NativeMap.IsMethod(name) || Builtins.TryGet(name, out _)
            || name is Uint8ArrayOfCall or Uint8ArrayFromCall || module.FunctionIndex.ContainsKey(name) || TryGetHostFunction(name, out _)
            ? SetCallbackKind.Callable : SetCallbackKind.Invalid;
    }

    // Array members that take callbacks execute here, where the interpreter
    // can re-enter script functions for each element.
    // Array-like length coercion of Array.from, spread, array rest and for-of. Compare exact
    // integral/decimal carriers before narrowing; Number() and object property defaults differ.
    internal static int ArrayFromLength(TsValue value, string operation = "Array.from")
    {
        TsThrownException TooLong() =>
            Builtins.ArrayScriptError("RangeError", $"{operation} length exceeds the supported range");

        int FromBinary64(double number)
        {
            if (double.IsNaN(number) || number <= 0)
                return 0;
            double truncated = Math.Truncate(number);
            return truncated <= Array.MaxLength ? checked((int)truncated) : throw TooLong();
        }

        return value switch
        {
            TsBoolValue b => b.Value ? 1 : 0,
            TsInt32Value i => i.Value <= 0 ? 0 : i.Value <= Array.MaxLength ? i.Value : throw TooLong(),
            TsInt64Value i => i.Value <= 0 ? 0 : i.Value <= Array.MaxLength ? checked((int)i.Value) : throw TooLong(),
            TsUInt64Value i => i.Value <= (ulong)Array.MaxLength ? checked((int)i.Value) : throw TooLong(),
            TsDecimalValue d => DecimalLength(d.Value),
            TsFloat32Value f => FromBinary64(f.Value),
            TsFloat64Value f => FromBinary64(f.Value),
            TsStringValue text => FromBinary64(EcmaNumberText.Parse(text.Value)),
            TsBigIntValue => throw Builtins.ArrayScriptError("TypeError", $"{operation} length cannot be BigInt"),
            _ => 0
        };

        int DecimalLength(decimal number)
        {
            if (number <= 0)
                return 0;
            decimal truncated = decimal.Truncate(number);
            return truncated <= Array.MaxLength ? checked((int)truncated) : throw TooLong();
        }
    }

    private TsValue ConstructUint8Array(TsValue[] args, BytecodeModule module, ExecutionContext ctx, CallFrame frame) =>
        Uint8ArrayOperations.ConstructActive(args, ctx, Uint8ArrayConversion(module, ctx, frame, checkAfterCall: true),
            Uint8ArrayPropertyRead(module, ctx, frame), Uint8ArraySourceResume(module, ctx, frame),
            (TsObjectValue source, bool text, out TsValue value)
                => TryUint8ArrayMapHook(source, text, module, ctx, frame, out value));

    private Uint8ArrayOperations.TryResumeSource Uint8ArraySourceResume(BytecodeModule module, ExecutionContext ctx,
        CallFrame frame) => (TsGeneratorValue generator, out TsValue value) =>
    {
        var step = (TsObjectValue)ResumeGenerator(generator, module, ctx, frame, GeneratorResume.Next, TsValue.Void);
        value = step.Value.GetField("value");
        return step.Value.GetField("done") is not TsBoolValue { Value: true };
    };

    private TsValue Uint8ArrayFrom(TsValue[] args, BytecodeModule module, ExecutionContext ctx, CallFrame frame)
    {
        // The mapper is checked before the source is touched.
        var mapper = args.Length > 1 ? args[1] : TsValue.Void;
        if (mapper is not TsVoid && (mapper is not TsFunctionValue function ||
            function.FunctionName.EndsWith("::.ctor", StringComparison.Ordinal)))
            throw Builtins.ArrayScriptError("TypeError", "Uint8Array.from mapper is not callable");
        var source = args.Length > 0 ? args[0] : TsValue.Void;
        if (source is TsNull or TsVoid)
            throw Builtins.ArrayScriptError("TypeError", "Uint8Array.from source is null or undefined");

        // Without a mapper these iterables convert exactly as the constructor converts them.
        if (mapper is TsVoid && (source is TsArrayValue or TsSetValue or TsMapValue or TsUint8ArrayValue
            or TsGeneratorValue { Frame.Function.IsAsync: not true }))
            return ConstructUint8Array([source], module, ctx, frame);

        var thisArg = args.Length > 2 ? args[2] : TsValue.Void;
        Func<TsValue, int, TsValue>? map = mapper is TsVoid ? null : (value, index) =>
            InvokeCallable(mapper, [value, TsValue.FromInt32(index)], module, ctx, frame, thisArg);
        return Uint8ArrayOperations.From(source, map, ctx, Uint8ArrayConversion(module, ctx, frame, checkAfterCall: true),
            Uint8ArrayPropertyRead(module, ctx, frame), Uint8ArraySourceResume(module, ctx, frame));
    }

    private TsValue ExecuteHigherOrderIntrinsic(string name, TsValue[] args, BytecodeModule module,
        ExecutionContext ctx, CallFrame frame)
    {
        TsValue Invoke(TsValue callee, params TsValue[] callArgs) =>
            InvokeCallable(callee, callArgs, module, ctx, frame);

        if (name == NativeUrlSearchParams.ForEach)
        {
            var uspState = NativeUrlSearchParams.RequireState(args);
            var uspCallback = args.Length > 1 ? args[1] : TsValue.Void;
            if (uspCallback is not TsFunctionValue)
                throw Builtins.ArrayScriptError("TypeError", "The \"callback\" argument must be of type function");
            for (int i = 0; i < uspState.Pairs.Count; i++) // live: observes appends and removals
            {
                ExecutionContext.Poll(i);
                Invoke(uspCallback, TsValue.FromString(uspState.Pairs[i].Value), TsValue.FromString(uspState.Pairs[i].Key), args[0]);
            }
            return TsValue.Void;
        }

        if (name == Uint8ArrayOfCall)
            return Uint8ArrayOperations.Of(args, ctx, Uint8ArrayConversion(module, ctx, frame, checkAfterCall: true));

        if (name == Uint8ArrayFromCall)
            return Uint8ArrayFrom(args, module, ctx, frame);

        if (name == "Array::from")
        {
            var mapFn = args.Length > 1 && args[1] is not TsVoid ? args[1] : null;
            var source = args.Length > 0 ? args[0] : TsValue.Void;
            // The observed empty native Array case rejects a supplied null eagerly.
            // Other supplied null routes keep their legacy invoke-time behavior.
            if (mapFn is not null and not TsNull and not TsFunctionValue
                || mapFn is TsNull && source is TsArrayValue array && array.Value.Count == 0)
                throw Builtins.ArrayScriptError("TypeError", "Array.from mapper is not callable");

            if (source is TsNull or TsVoid)
                throw Builtins.ArrayScriptError("TypeError", "Array.from source is null or undefined");

            var thisArg = args.Length > 2 ? args[2] : TsValue.Void;
            // RT-85: every result belongs to the ledger and a known length is paid before it is built.
            TsArray result = null!;
            void Start(int length) => result = ctx.Heap.AllocateNativeArray(length);
            TsValue Finish() => new TsArrayValue(result);
            // A mapper may be a native that runs no instruction, and a live source may grow under it.
            void AddMapped(TsValue value, int index)
            {
                ctx.Debit(1);
                ctx.CheckMemory();
                result.Add(mapFn is null ? value :
                    InvokeCallable(mapFn, [value, TsValue.FromInt32(index)], module, ctx, frame, thisArg));
            }

            bool hasLiveMapper = mapFn is TsFunctionValue function
                && !function.FunctionName.EndsWith("::.ctor", StringComparison.Ordinal);
            if (source is TsObjectValue objectValue && objectValue.Value.NativeUrlSearchParams is null)
            {
                var fields = objectValue.Value.Fields;
                int length = fields.TryGetValue("length", out var rawLength) ? ArrayFromLength(rawLength) : 0;
                TsValue ReadField(int index) =>
                    fields.TryGetValue(index.ToString(CultureInfo.InvariantCulture), out var item) ? item : TsValue.Void;

                // Only a supported ordinary function uses live indexed reads. Preserve
                // the historical snapshot before invoking a supplied null or class guard.
                if (hasLiveMapper)
                {
                    Start(length);
                    for (int i = 0; i < length; i++)
                        AddMapped(ReadField(i), i);
                    return Finish();
                }

                ctx.Debit(length);
                var snapshot = ctx.Heap.AllocateNativeArray(length);
                for (int i = 0; i < length; i++)
                {
                    CheckpointCancellation(ctx, i);
                    snapshot.Add(ReadField(i));
                }
                if (mapFn is null)
                    return new TsArrayValue(snapshot);
                Start(0);
                for (int i = 0; i < snapshot.Count; i++)
                    AddMapped(snapshot.Get(i), i);
                return Finish();
            }

            if (source is TsBoolValue or TsInt32Value or TsInt64Value or TsUInt64Value
                or TsFloat32Value or TsFloat64Value or TsDecimalValue or TsBigIntValue)
            {
                Start(0);
                return Finish();
            }

            if (hasLiveMapper)
            {
                switch (source)
                {
                    case TsArrayValue arrayValue:
                        Start(arrayValue.Value.Count);
                        for (int i = 0; i < arrayValue.Value.Count; i++)
                            AddMapped(arrayValue.Value.Get(i), i);
                        return Finish();
                    case TsUint8ArrayValue bytesValue:
                        Start(bytesValue.Length);
                        for (int i = 0; i < bytesValue.Length; i++)
                            AddMapped(TsValue.FromInt32(bytesValue.Get(i)), i);
                        return Finish();
                    case TsMapValue mapValue:
                    {
                        var map = mapValue.Value;
                        Start(map.Count);
                        var cursor = map.BeginForEach();
                        try
                        {
                            int index = 0;
                            while (map.TryReadForEachEntry(cursor, out var entry))
                            {
                                var pair = ctx.Heap.AllocateNativeArray(2);
                                pair.Add(entry.Key);
                                pair.Add(entry.Value);
                                AddMapped(new TsArrayValue(pair), index++);
                            }
                            return Finish();
                        }
                        finally
                        {
                            map.EndForEach(cursor);
                        }
                    }
                    case TsSetValue setValue:
                    {
                        var set = setValue.Value;
                        Start(set.Count);
                        var cursor = set.BeginForEach();
                        try
                        {
                            int index = 0;
                            while (set.TryReadForEachValue(cursor, out var value))
                                AddMapped(value, index++);
                            return Finish();
                        }
                        finally
                        {
                            set.EndForEach(cursor);
                        }
                    }
                }
            }

            var values = MaterializeIterable(source, module, ctx, frame, ordinary: false);
            if (mapFn is null)
                return new TsArrayValue(values);
            Start(values.Count);
            for (int i = 0; i < values.Count; i++)
                AddMapped(values.Get(i), i);
            return Finish();
        }

        if (name == "Map::forEach")
        {
            var mapReceiver = NativeMap.RequireReceiver(args);
            if (NativeMap.ArgOrVoid(args, 1) is not TsFunctionValue mapCallback)
                throw NativeMap.TypeError("Map.forEach callback is not callable");

            var thisArg = NativeMap.ArgOrVoid(args, 2);
            var map = mapReceiver.Value;
            var cursor = map.BeginForEach();
            try
            {
                for (int i = 0; map.TryReadForEachEntry(cursor, out var entry); i++)
                {
                    ExecutionContext.Poll(i);
                    if (mapCallback.FunctionName.EndsWith("::.ctor", StringComparison.Ordinal))
                        throw NativeMap.TypeError("Class constructor cannot be invoked without 'new'");
                    InvokeCallable(mapCallback, [entry.Value, entry.Key, mapReceiver], module, ctx, frame, thisArg);
                }
            }
            finally
            {
                map.EndForEach(cursor);
            }
            return TsValue.Void;
        }

        if (name == NativeSet.ForEach)
        {
            var setReceiver = NativeSet.RequireReceiver(args);
            if (NativeSet.ArgOrVoid(args, 1) is not TsFunctionValue setCallback)
                throw NativeSet.TypeError("Set.forEach callback is not callable");
            var callbackKind = ClassifySetCallback(setCallback, module);
            if (callbackKind == SetCallbackKind.Invalid)
                throw NativeSet.TypeError("Set.forEach callback is not callable");

            var thisArg = NativeSet.ArgOrVoid(args, 2);
            var set = setReceiver.Value;
            var cursor = set.BeginForEach();
            try
            {
                for (int i = 0; set.TryReadForEachValue(cursor, out var value); i++)
                {
                    ExecutionContext.Poll(i);
                    if (callbackKind == SetCallbackKind.ClassReference)
                        throw NativeSet.TypeError("Class constructor cannot be invoked without 'new'");
                    InvokeCallable(setCallback, [value, value, setReceiver], module, ctx, frame, thisArg);
                }
            }
            finally
            {
                set.EndForEach(cursor);
            }
            return TsValue.Void;
        }

        if (args.Length == 0 || args[0] is not TsArrayValue receiver)
        {
            var actual = args.Length == 0 ? "<missing>" : DescribeValue(args[0]);
            throw new InvalidOperationException($"'{name}' requires an array receiver, got {actual}");
        }
        var arr = receiver.Value;
        var callback = args.Length > 1 ? args[1] : null;
        if (name == "Array::sort") arr.ChargeGrowthTo(ctx.Heap); // its write-back may extend a shortened array

        // Array element callbacks have three positional arguments and an independent thisArg.
        TsValue InvokeElement(TsValue value, int index)
        {
            var indexValue = TsValue.FromInt32(index);
            return args.Length > 2
                ? InvokeCallable(callback!, [value, indexValue, args[0]], module, ctx, frame, args[2])
                : Invoke(callback!, value, indexValue, args[0]);
        }

        switch (name)
        {
            case "Array::map":
            {
                var initialLength = arr.Count;
                var mapped = new TsArray(initialLength);
                for (int i = 0; i < initialLength; i++)
                {
                    ExecutionContext.Poll(i);
                    if (arr.IsHole(i))
                    {
                        mapped.SetHole(i);
                    }
                    else
                    {
                        mapped.Set(i, InvokeElement(arr.Get(i), i));
                    }
                }
                return new TsArrayValue(mapped);
            }
            case "Array::flatMap":
            {
                var initialLength = arr.Count;
                var flat = new TsArray(initialLength);
                for (int i = 0; i < initialLength; i++)
                {
                    ExecutionContext.Poll(i);
                    if (arr.IsHole(i)) continue;
                    var produced = InvokeElement(arr.Get(i), i);
                    if (produced is TsArrayValue nested)
                    {
                        for (int j = 0; j < nested.Value.Count; j++)
                        {
                            ExecutionContext.Poll(j);
                            if (nested.Value.IsHole(j)) continue;
                            flat.Add(nested.Value.Get(j));
                        }
                    }
                    else
                        flat.Add(produced);
                }
                return new TsArrayValue(flat);
            }
            case "Array::filter":
            {
                var initialLength = arr.Count;
                var filtered = new TsArray();
                for (int i = 0; i < initialLength; i++)
                {
                    ExecutionContext.Poll(i);
                    if (arr.IsHole(i)) continue;
                    var element = arr.Get(i);
                    if (AsBool(InvokeElement(element, i)))
                        filtered.Add(element);
                }
                return new TsArrayValue(filtered);
            }
            case "Array::forEach":
            {
                var initialLength = arr.Count;
                for (int i = 0; i < initialLength; i++)
                {
                    ExecutionContext.Poll(i);
                    if (arr.IsHole(i)) continue;
                    InvokeElement(arr.Get(i), i);
                }
                return TsValue.Void;
            }
            case "Array::reduce":
            {
                int initialCount = arr.Count;
                if (callback is not TsFunctionValue reducer)
                {
                    var error = new TsObject("TypeError");
                    error.SetField("name", TsValue.FromString("TypeError"));
                    error.SetField("message", TsValue.FromString("Array.reduce callback is not callable"));
                    throw new TsThrownException(TsValue.FromObject(error));
                }
                int start = 0;
                TsValue accumulator;
                if (args.Length > 2)
                {
                    accumulator = args[2];
                }
                else
                {
                    while (start < initialCount && arr.IsHole(start)) start++;
                    if (start >= initialCount)
                    {
                        var error = new TsObject("TypeError");
                        error.SetField("name", TsValue.FromString("TypeError"));
                        error.SetField("message", TsValue.FromString("Reduce of empty array with no initial value"));
                        throw new TsThrownException(TsValue.FromObject(error));
                    }
                    accumulator = arr.Get(start);
                    start++;
                }
                for (int i = start; i < initialCount; i++)
                {
                    ExecutionContext.Poll(i);
                    if (arr.IsHole(i)) continue;
                    accumulator = Invoke(reducer, accumulator, arr.Get(i), TsValue.FromInt32(i), args[0]);
                }
                return accumulator;
            }
            case "Array::some":
            {
                int initialCount = arr.Count;
                for (int i = 0; i < initialCount; i++)
                {
                    ExecutionContext.Poll(i);
                    if (arr.IsHole(i)) continue;
                    if (AsBool(InvokeElement(arr.Get(i), i)))
                        return new TsBoolValue(true);
                }
                return new TsBoolValue(false);
            }
            case "Array::every":
            {
                int initialCount = arr.Count;
                for (int i = 0; i < initialCount; i++)
                {
                    ExecutionContext.Poll(i);
                    if (arr.IsHole(i)) continue;
                    if (!AsBool(InvokeElement(arr.Get(i), i)))
                        return new TsBoolValue(false);
                }
                return new TsBoolValue(true);
            }
            case "Array::find":
            {
                var initialLength = arr.Count;
                for (int i = 0; i < initialLength; i++)
                {
                    ExecutionContext.Poll(i);
                    var element = arr.Get(i);
                    if (AsBool(InvokeElement(element, i)))
                        return element;
                }
                return TsValue.Void;
            }
            case "Array::findLast":
            case "Array::findLastIndex":
            {
                var returnIndex = name == "Array::findLastIndex";
                var initialLength = arr.Count;
                for (int i = initialLength - 1; i >= 0; i--)
                {
                    ExecutionContext.Poll(initialLength - 1 - i);
                    var element = arr.Get(i);
                    if (AsBool(InvokeElement(element, i)))
                        return returnIndex ? TsValue.FromInt32(i) : element;
                }
                return returnIndex ? TsValue.FromInt32(-1) : TsValue.Void;
            }
            case "Array::findIndex":
            {
                var initialLength = arr.Count;
                for (int i = 0; i < initialLength; i++)
                {
                    ExecutionContext.Poll(i);
                    if (AsBool(InvokeElement(arr.Get(i), i)))
                        return TsValue.FromInt32(i);
                }
                return TsValue.FromInt32(-1);
            }
            case "Array::sort":
            {
                if (arr.IsTemplateFrozen && callback is not (null or TsVoid or TsFunctionValue))
                    throw Builtins.ArrayScriptError("TypeError", "Array sort comparator is not callable");
                if (arr.IsTemplateFrozen && arr.Count < 2)
                    return receiver;
                if (!arr.IsTemplateFrozen && callback is (null or TsVoid) && TrySortDefaultPrimitives(arr))
                    return receiver;
                if (callback is null or TsVoid)
                {
                    var hasHole = false;
                    var eligible = true;
                    for (int i = 0; i < arr.Count; i++)
                    {
                        if (arr.IsHole(i))
                            hasHole = true;
                        else if (arr.Get(i) is not (TsStringValue or TsVoid))
                        {
                            eligible = false;
                            break;
                        }
                    }

                    if (hasHole && eligible)
                    {
                        // Sort only present entries; explicit undefined sorts after strings, not as a hole.
                        var present = new List<TsValue>();
                        for (int i = 0; i < arr.Count; i++)
                            if (!arr.IsHole(i))
                                present.Add(arr.Get(i));

                        var ordered = present
                            .OrderBy(static value => value is TsVoid)
                            .ThenBy(static value => (value as TsStringValue)?.Value, StringComparer.Ordinal)
                            .ToArray();
                        for (int i = 0; i < ordered.Length; i++) arr.Set(i, ordered[i]);
                        for (int i = ordered.Length; i < arr.Count; i++) arr.SetHole(i);
                        return receiver;
                    }
                }

                if (callback is TsFunctionValue comparator &&
                    !comparator.FunctionName.EndsWith("::.ctor", StringComparison.Ordinal))
                {
                    var length = arr.Count;
                    for (int i = 0; i < length; i++)
                    {
                        if (!arr.IsHole(i)) continue;

                        // Snapshot present entries before comparison; holes are not undefined entries.
                        var defined = new List<(TsValue Value, int Index)>();
                        var undefined = new List<TsValue>();
                        for (int j = 0; j < length; j++)
                        {
                            if (arr.IsHole(j)) continue;
                            var value = arr.Get(j);
                            if (value is TsVoid)
                                undefined.Add(value);
                            else
                                defined.Add((value, j));
                        }

                        // A comparator that throws must not unwind through the BCL sort (it wraps and rethrows at
                        // every nesting level, which costs C# stack): record it, finish the sort, rethrow after.
                        Exception? comparatorThrew = null;
                        defined.Sort((a, b) =>
                        {
                            if (comparatorThrew != null) return 0;
                            try
                            {
                                var result = AsFloat64(Invoke(comparator, a.Value, b.Value));
                                var order = double.IsNaN(result) ? 0 : Math.Sign(result);
                                return order != 0 ? order : a.Index.CompareTo(b.Index);
                            }
                            catch (Exception thrown) when (LeavesTheSortUnwrapped(thrown)) { comparatorThrew = thrown; return 0; }
                        });
                        if (comparatorThrew != null)
                            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(comparatorThrew).Throw();

                        var target = 0;
                        foreach (var item in defined) arr.Set(target++, item.Value);
                        foreach (var item in undefined) arr.Set(target++, item);
                        for (; target < length; target++) arr.DeleteAt(target);
                        return receiver;
                    }
                }

                var items = new TsValue[arr.Count];
                var skipUndefinedComparison = callback is TsFunctionValue;
                for (int i = 0; i < arr.Count; i++)
                {
                    ExecutionContext.Poll(i);
                    items[i] = arr.Get(i);
                    // Preserve the legacy behavior for comparator shapes not handled above.
                    if (skipUndefinedComparison && arr.IsHole(i))
                        skipUndefinedComparison = false;
                }
                if (callback != null && callback is not TsVoid)
                {
                    try
                    {
                        Exception? comparatorThrew = null;
                        Array.Sort(items, (a, b) =>
                        {
                            if (comparatorThrew != null) return 0;
                            if (skipUndefinedComparison)
                            {
                                if (a is TsVoid) return b is TsVoid ? 0 : 1;
                                if (b is TsVoid) return -1;
                            }
                            try
                            {
                                var result = AsFloat64(Invoke(callback, a, b));
                                return double.IsNaN(result) ? 0 : Math.Sign(result);
                            }
                            catch (Exception thrown) when (LeavesTheSortUnwrapped(thrown)) { comparatorThrew = thrown; return 0; }
                        });
                        if (comparatorThrew != null)
                            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(comparatorThrew).Throw();
                    }
                    catch (InvalidOperationException ex) when (arr.IsTemplateFrozen && ex.InnerException is TsThrownException thrown)
                    {
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(thrown).Throw();
                    }
                }
                else if (Array.TrueForAll(items, IsDefaultIntegerSortKey))
                    Array.Sort(items, static (a, b) =>
                        string.CompareOrdinal(DefaultIntegerSortKey(a), DefaultIntegerSortKey(b)));
                else if (BuildDefaultFractionalSortKeys(arr, items) is { } keys)
                    Array.Sort(keys, items, StringComparer.Ordinal);
                else
                {
                    try { Array.Sort(items, DefaultSortComparison); }
                    catch (InvalidOperationException ex) when (ex.InnerException is OperationCanceledException cancelled)
                    {
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(cancelled).Throw();
                    }
                }
                ctx.CheckCancellation(); // the BCL sort cannot be interrupted; nothing is written back yet
                for (int i = 0; i < items.Length; i++) arr.Set(i, items[i]);
                return receiver;

                static bool IsDefaultIntegerSortKey(TsValue item) =>
                    item is TsInt32Value ||
                    (item is TsFloat64Value { Value: var value } &&
                     double.IsFinite(value) && value >= int.MinValue && value <= int.MaxValue &&
                     value == Math.Truncate(value));

                // Called only after all items pass the guard. Format keys without replacing the elements.
                static string DefaultIntegerSortKey(TsValue item) =>
                    (item is TsInt32Value integer ? integer.Value : checked((int)((TsFloat64Value)item).Value))
                    .ToString(CultureInfo.InvariantCulture);

                // Only use ordinal keys when the entire dense numeric array has fixed-decimal
                // spellings in this domain. Keep the original wrappers and the legacy fallback.
                static string[]? BuildDefaultFractionalSortKeys(TsArray array, TsValue[] items)
                {
                    var keys = new string[items.Length];
                    var hasFraction = false;
                    for (int i = 0; i < items.Length; i++)
                    {
                        ExecutionContext.Poll(i);
                        if (array.IsHole(i))
                            return null;
                        var item = items[i];
                        if (IsDefaultIntegerSortKey(item))
                        {
                            keys[i] = DefaultIntegerSortKey(item);
                            continue;
                        }

                        if (item is not TsFloat64Value { Value: var value } ||
                            !double.IsFinite(value) || value < int.MinValue || value > int.MaxValue ||
                            value == Math.Truncate(value) || Math.Abs(value) < 1e-4)
                            return null;

                        var key = value.ToString("R", CultureInfo.InvariantCulture);
                        if (!key.Contains('.') || key.Contains('e') || key.Contains('E'))
                            return null;
                        keys[i] = key;
                        hasFraction = true;
                    }
                    return hasFraction ? keys : null;
                }
            }
            default:
                throw new InvalidOperationException($"Unknown intrinsic '{name}'");
        }
    }

    // A script throw, a refused quota and a cancellation reach the caller of sort as themselves; the CLR
    // would wrap any of them in its own "Failed to compare two elements" exception.
    private static bool LeavesTheSortUnwrapped(Exception thrown) =>
        thrown is TsThrownException or OperationCanceledException ||
        thrown is InvalidOperationException &&
        (thrown.Message.StartsWith("Memory limit exceeded", StringComparison.Ordinal) ||
         thrown.Message.StartsWith("Execution limit exceeded", StringComparison.Ordinal));

    private static bool TrySortDefaultPrimitives(TsArray array)
    {
        int length = array.Count;
        // Disqualify the whole array before forming any keys or writing a slot.
        for (int i = 0; i < length; i++)
        {
            ExecutionContext.Poll(i);
            if (!array.IsHole(i) && array.Get(i) is not (TsStringValue or TsBoolValue or TsNull or TsVoid
                or TsInt32Value or TsInt64Value or TsUInt64Value or TsBigIntValue
                or TsFloat32Value or TsFloat64Value or TsDecimalValue))
                return false;
        }

        if (length < 2)
            return true;

        // Capacity follows presence, not length. Keep even distinct undefined wrappers.
        var defined = new List<(TsValue Value, string Key, int Index)>();
        var undefined = new List<TsValue>();
        for (int i = 0; i < length; i++)
        {
            ExecutionContext.Poll(i);
            if (array.IsHole(i))
                continue;
            var value = array.Get(i);
            if (value is TsVoid)
                undefined.Add(value);
            else
                defined.Add((value, DefaultPrimitiveSortKey(value), i));
        }

        defined.Sort(static (a, b) =>
        {
            int order = string.CompareOrdinal(a.Key, b.Key);
            return order != 0 ? order : a.Index.CompareTo(b.Index);
        });
        ExecutionContext.Running?.CheckCancellation(); // nothing is written back yet
        int target = 0;
        foreach (var item in defined)
            array.Set(target++, item.Value);
        foreach (var value in undefined)
            array.Set(target++, value);
        for (; target < length; target++)
            if (!array.IsHole(target))
                array.DeleteAt(target);
        return true;
    }

    private static string DefaultPrimitiveSortKey(TsValue value) => value switch
    {
        TsStringValue text => text.Value,
        TsBoolValue flag => flag.Value ? "true" : "false",
        TsNull => "null",
        TsInt32Value integer => integer.Value.ToString(CultureInfo.InvariantCulture),
        TsInt64Value integer => integer.Value.ToString(CultureInfo.InvariantCulture),
        TsUInt64Value integer => integer.Value.ToString(CultureInfo.InvariantCulture),
        TsBigIntValue integer => integer.Value.ToString(CultureInfo.InvariantCulture),
        TsFloat32Value number => DefaultSortNumberKey.Format(number.Value),
        TsFloat64Value number => DefaultSortNumberKey.Format(number.Value),
        TsDecimalValue number => number.Value.ToString(CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException("Unsupported default array sort key")
    };

    private static int DefaultSortComparison(TsValue left, TsValue right)
    {
        if (left is TsStringValue ls && right is TsStringValue rs)
            return string.CompareOrdinal(ls.Value, rs.Value);
        return AsFloat64(left).CompareTo(AsFloat64(right));
    }

    private static bool GenericEquals(TsValue left, TsValue right)
    {
        if (left is TsNull or TsVoid && right is TsNull or TsVoid) return true;
        if (left is TsNull or TsVoid || right is TsNull or TsVoid) return false;
        if (left is TsStringValue ls && right is TsStringValue rs) return ls.Value == rs.Value;
        if (left is TsBoolValue lb && right is TsBoolValue rb) return lb.Value == rb.Value;
        if (left is TsObjectValue lo && right is TsObjectValue ro) return ReferenceEquals(lo.Value, ro.Value);
        if (left is TsArrayValue la && right is TsArrayValue ra) return ReferenceEquals(la.Value, ra.Value);
        if (left is TsUint8ArrayValue && right is TsUint8ArrayValue) return ReferenceEquals(left, right);
        if ((IsBigIntValue(left) || IsBigIntValue(right)) && (IsBigIntValue(left) || IsNumericValue(left)) && (IsBigIntValue(right) || IsNumericValue(right))) return NumericOps.Eq(left, right);
        if (IsNumericValue(left) && IsNumericValue(right)) return NumericOps.Eq(left, right);
        // Ciclo 10 (W, W-11): el `==` no estricto entre una función y otra
        // cosa es `false` vía StrictEquals.
        if (left is TsFunctionValue || right is TsFunctionValue)
            return StrictEquals(left, right);
        return false;
    }

    // Copy only represented own slots. In particular, a byte view enumerates
    // its logical window, and a string contributes UTF-16 units, not runes.
    // Objects copy in JS key order (array indices first), through SetField so a
    // tracked target keeps its ordered-key view.
    private static void CopyOwnObjectFields(TsValue source, TsObject target, ExecutionContext ctx, HashSet<string>? excluded = null)
    {
        bool Include(string key) => excluded is null || !excluded.Contains(key);
        switch (source)
        {
            case TsObjectValue obj:
                foreach (var key in NativeObjectKeys.OrderedOwnKeys(obj.Value, ctx))
                    if (Include(key)) target.SetField(key, obj.Value.Fields[key], ctx);
                break;
            case TsArrayValue array:
                for (int i = 0; i < array.Value.Count; i++)
                {
                    if (array.Value.IsHole(i)) continue;
                    string key = i.ToString(CultureInfo.InvariantCulture);
                    if (Include(key)) target.SetField(key, array.Value.Get(i), ctx);
                }
                break;
            case TsStringValue text:
                for (int i = 0; i < text.Value.Length; i++)
                {
                    string key = i.ToString(CultureInfo.InvariantCulture);
                    if (Include(key)) target.SetField(key, TsValue.FromString(text.Value[i].ToString()), ctx);
                }
                break;
            case TsUint8ArrayValue bytes:
                for (int i = 0; i < bytes.Length; i++)
                {
                    string key = i.ToString(CultureInfo.InvariantCulture);
                    if (Include(key)) target.SetField(key, TsValue.FromFloat64(bytes.Get(i)), ctx);
                }
                break;
        }
    }

    private static bool TryObjectRestIndex(string key, out int index)
    {
        index = 0;
        if (key.Length == 0 || (key.Length > 1 && key[0] == '0')) return false;
        foreach (char c in key)
        {
            int digit = c - '0';
            if ((uint)digit > 9 || index > (int.MaxValue - digit) / 10) return false;
            index = index * 10 + digit;
        }
        return true;
    }

    private static TsValue NormalizeObjectRestKey(TsValue receiver, TsValue raw)
    {
        if (receiver is not (TsObjectValue { Value.TypeName: "Object" } or TsArrayValue or
            TsStringValue or TsUint8ArrayValue))
            return TsValue.Void;

        var text = raw switch
        {
            TsStringValue str => str,
            TsInt32Value n => new TsStringValue(n.Value.ToString(CultureInfo.InvariantCulture)),
            TsFloat64Value n when n.Value >= int.MinValue && n.Value <= int.MaxValue &&
                n.Value == Math.Truncate(n.Value) => new TsStringValue(((int)n.Value).ToString(CultureInfo.InvariantCulture)),
            _ => null,
        };
        if (text is null) return TsValue.Void;
        return receiver switch
        {
            TsStringValue when !TryObjectRestIndex(text.Value, out _) => TsValue.Void,
            TsArrayValue when text.Value != "length" && !TryObjectRestIndex(text.Value, out _) => TsValue.Void,
            _ => text,
        };
    }

    private static TsValue ReadObjectRestKey(TsValue receiver, TsValue raw, TsValue normalized)
    {
        if (normalized is TsVoid) return ReadElementValue(receiver, raw);
        if (normalized is not TsStringValue key)
            throw new InvalidOperationException("Computed object rest requires a normalized property key");

        return receiver switch
        {
            TsObjectValue { Value.TypeName: "Object" } obj => obj.Value.GetField(key.Value),
            TsArrayValue array when key.Value == "length" => TsValue.FromInt32(array.Value.Count),
            TsArrayValue array when TryObjectRestIndex(key.Value, out int index) => array.Value.Get(index),
            TsStringValue text => NativeString.Read(text, key),
            TsUint8ArrayValue bytes => Uint8ArrayOperations.ReadElement(bytes, key),
            _ => ReadElementValue(receiver, raw),
        };
    }

    // RT-55 stage 1: a store through null/undefined is a catchable script TypeError
    // (V8 wording), and `null[x]` no longer escapes as an uncatchable host exception.
    private static TsThrownException NullishStoreError(TsValue receiver, string key) =>
        Builtins.ArrayScriptError("TypeError",
            $"Cannot set properties of {(receiver is TsNull ? "null" : "undefined")} (setting '{key}')");

    private static TsThrownException NullishDeleteError() =>
        Builtins.ArrayScriptError("TypeError", "Cannot convert undefined or null to object");

    // RT-55 stage 2: `o.m()` on a nullish receiver, and a call of a non-function value.
    // The runtime has no source text, so the callee is named by its selector or its value.
    private static TsThrownException NullishCallError(TsValue receiver, string key) =>
        Builtins.ArrayScriptError("TypeError",
            $"Cannot read properties of {(receiver is TsNull ? "null" : "undefined")} (reading '{key}')");

    // Never leak CLR type names: heap values print as V8 does for a bare object or array.
    private static string DescribeCallee(TsValue callee) => callee switch
    {
        TsNull => "null",
        TsVoid => "undefined",
        TsArrayValue => "[object Array]",
        TsStringValue text => $"\"{text.Value}\"",
        TsInt32Value or TsInt64Value or TsFloat64Value or TsBoolValue or TsDecimalValue => callee.ToString() ?? "value",
        _ => "[object Object]",
    };

    private static TsThrownException NotAFunctionError(TsValue callee) =>
        callee is TsVoid { TdzName: { } tdz }
            ? Builtins.TdzError(tdz)
            : Builtins.ArrayScriptError("TypeError",
            $"{DescribeCallee(callee)} is not a function");

    // RT-55 stage 3: `x.y` / `x[k]` on null or undefined (V8 wording, same text as NullishCallError).
    private static TsThrownException NullishReadError(TsValue receiver, TsValue index) =>
        NullishReadError(receiver, NullishKeyText(index));

    private static TsThrownException NullishReadError(TsValue receiver, string key) =>
        Builtins.ArrayScriptError("TypeError",
            $"Cannot read properties of {(receiver is TsNull ? "null" : "undefined")} (reading '{key}')");

    // `const {...r} = null` and `const {[k]: v, ...r} = undefined`: a TypeError in both modes (was a host exception).
    private static TsThrownException NullishDestructureError(TsValue source) =>
        Builtins.ArrayScriptError("TypeError",
            $"Cannot destructure '{(source is TsNull ? "null" : "undefined")}' as it is {(source is TsNull ? "null" : "undefined")}.");

    // `const [...r] = null`: a TypeError in both modes (was a host exception).
    // RT-61: the same error for spread (`[...x]`, `f(...x)`), `for (x of y)` and array rest on null, undefined or a
    // non-iterable. There is no source text at run time (V8 prints `x is not iterable`), so a primitive names its
    // type and value like V8's builtin form.
    private static TsThrownException NotIterableError(TsValue source) =>
        Builtins.ArrayScriptError("TypeError", source switch
        {
            TsNull => "null is not iterable",
            TsVoid => "undefined is not iterable (cannot read property Symbol(Symbol.iterator))",
            TsBoolValue or TsInt32Value or TsInt64Value or TsUInt64Value or TsFloat32Value or TsFloat64Value or TsDecimalValue
                => $"{PrimitiveTypeofText(source)} {PrimitiveValueText(source)} is not iterable (cannot read property Symbol(Symbol.iterator))",
            TsBigIntValue => $"bigint {PrimitiveValueText(source)} is not iterable (cannot read property Symbol(Symbol.iterator))",
            _ => "object is not iterable (cannot read property Symbol(Symbol.iterator))",
        });

    // RT-61: `"x" in null` / `in 5` / `in "str"`, V8 wording (the receiver is printed by value).
    private static TsThrownException InOperatorTypeError(string key, TsValue receiver) =>
        Builtins.ArrayScriptError("TypeError", $"Cannot use 'in' operator to search for '{key}' in {receiver switch
        {
            TsNull => "null",
            TsVoid => "undefined",
            TsStringValue text => text.Value,
            _ => PrimitiveValueText(receiver),
        }}");

    private static string PrimitiveTypeofText(TsValue value) => value is TsBoolValue ? "boolean" : "number";

    private static string PrimitiveValueText(TsValue value) => value is TsBoolValue flag
        ? (flag.Value ? "true" : "false")
        : value.ToString() ?? "value";

    // Message-only key text: never leaks a CLR type name (`undefined[{}]` reads '[object Object]' like V8,
    // an array key joins its elements with commas). Property keys themselves still go through ToPropertyKey.
    // RT-85: the TypeError is catchable, so its key is cut: a shared array would otherwise expand without bound.
    private const int NullishKeyLimit = 1024;

    private static string NullishKeyText(TsValue key)
    {
        var text = new System.Text.StringBuilder();
        var active = new HashSet<TsArray>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(TsArray Array, int Next)>();
        Visit(key);
        while (text.Length <= NullishKeyLimit && pending.TryPop(out var frame))
        {
            if (frame.Next >= frame.Array.Count)
            {
                active.Remove(frame.Array);
                continue;
            }
            pending.Push((frame.Array, frame.Next + 1));
            if (frame.Next > 0) text.Append(',');
            if (frame.Array.Get(frame.Next) is var element and not (TsNull or TsVoid))
                Visit(element);
        }
        if (text.Length <= NullishKeyLimit) return text.ToString();
        text.Length = NullishKeyLimit;
        return text.Append("...").ToString();

        void Visit(TsValue value)
        {
            if (value is TsArrayValue array)
            {
                if (active.Add(array.Value)) pending.Push((array.Value, 0)); // a cycle joins as nothing
                return;
            }
            string leaf = value switch
            {
                TsObjectValue or TsMapValue or TsSetValue or TsRegexValue or TsGeneratorValue or TsUint8ArrayValue => "[object Object]",
                TsFunctionValue => "function",
                _ => ToPropertyKey(value),
            };
            text.Append(leaf, 0, Math.Min(leaf.Length, NullishKeyLimit + 1));
        }
    }

    // A store names its key as the property would be named, cut the same way.
    private static string NullishStoreKeyText(TsValue key)
    {
        string text = key is TsUint8ArrayValue bytes ? bytes.DiagnosticText() : ToPropertyKey(key);
        return text.Length <= NullishKeyLimit ? text : string.Concat(text.AsSpan(0, NullishKeyLimit), "...");
    }

    private static TsValue ReadElementValue(TsValue target, TsValue index) => target switch
    {
        TsArrayValue { Value.IsTemplateFrozen: true } template => ReadTemplateProperty(template.Value, TemplatePropertyKey(index)),
        TsArrayValue array when index is TsStringValue name && array.ReadMatchProperty(name.Value) is { } property => property,
        TsArrayValue array => JsArrayIndex.Read(array.Value, index, name => ReadFieldValue(array, name)),
        TsUint8ArrayValue bytes => Uint8ArrayOperations.ReadElement(bytes, index),
        TsStringValue text => NativeString.Read(text, index),
        TsFunctionValue bigInt when index is TsStringValue key &&
            NativeBigInt.Read(bigInt, key.Value) is { } member => member,
        TsFunctionValue function when index is TsStringValue key &&
            NativeString.ReadFactory(function, key.Value) is { } factory => factory,
        TsMapValue map => NativeMap.IsSizeKey(index) ? ReadFieldValue(map, "size") : map.Value.Get(index),
        TsSetValue set when index is TsStringValue name => NativeSet.ReadProperty(set, name.Value),
        TsRegexValue regex when index is TsStringValue name => NativeRegex.ReadProperty(regex, name.Value),
        TsGeneratorValue generator when index is TsStringValue name => ReadFieldValue(generator, name.Value),
        TsObjectValue { Value.NativeStringBacking: not null } box => NativeString.ReadBox(box.Value, StringBoxPropertyKey(index)),
        TsObjectValue obj => ReadFieldValue(obj, ToPropertyKey(index)),
        TsNull => throw NullishReadError(target, index),
        TsVoid => TsValue.Null, // nullish receiver: unchanged legacy lenient read (TypeError is a separate ticket)
        _ => TsValue.Void,
    };

    // An exact, current-image competitor can only suppress the legacy
    // slot's new fallback. No property operation inspects or warms a site's
    // virtual call cache, and no managed function is exposed reflectively.
    private static TsValue ReadDateLocalProperty(TsObjectValue date, string key, BytecodeModule module)
    {
        if (NativeDate.LocalReader(key) is not { } local)
            return NativeDate.ReadProperty(date, key);
        if (date.Value.Fields.TryGetValue(key, out var own))
            return own;
        return date.Value.NativeDateMutationEligible || !module.FunctionIndex.ContainsKey(date.Value.TypeName + "::" + key)
            ? local.Reference : TsValue.Void;
    }

    private static bool IsDateLocalCall(TsValue receiver, TsValue key, bool valueSelected, BytecodeModule module)
    {
        if (receiver is not TsObjectValue { Value.NativeDateTimestamp: not null } date || key is not TsStringValue text)
            return false;
        if (date.Value.NativeDateMutationEligible && NativeDate.LocalReader(text.Value) != null)
            return true;
        // Ordinary own values continue using their stock selected-value ABI.
        return (date.Value.NativeDateMutationEligible || valueSelected) &&
            NativeDate.GetIntrinsicMethod(ReadDateLocalProperty(date, text.Value, module)) is { IsLocal: true };
    }

    private static TsValue ReadFieldValue(TsValue receiver, string fieldName) => receiver switch
    {
        TsObjectValue { Value.NativeStringBacking: not null } box => NativeString.ReadBox(box.Value, fieldName),
        TsObjectValue { Value.NativeDateTimestamp: not null } date => NativeDate.ReadProperty(date, fieldName),
        TsObjectValue { Value.NativeUrlSearchParams: { } usp } uspObj => NativeUrlSearchParams.ReadProperty(uspObj, fieldName, usp),
        TsObjectValue objVal => ErrorMembers.ReadField(objVal.Value, fieldName),
        TsArrayValue { Value.IsTemplateFrozen: true } template => ReadTemplateProperty(template.Value, fieldName),
        TsArrayValue matchArray when fieldName != "length" && matchArray.ReadMatchProperty(fieldName) is { } property => property,
        TsArrayValue arrVal when fieldName == "length" => TsValue.FromInt32(arrVal.Value.Count),
        TsMapValue mapVal => NativeMap.ReadProperty(mapVal, fieldName),
        TsSetValue setVal => NativeSet.ReadProperty(setVal, fieldName),
        TsRegexValue regex => NativeRegex.ReadProperty(regex, fieldName),
        TsGeneratorValue g when g.Frame?.Function.IsAsync != true => fieldName switch
        {
            "next" => GeneratorNextReference,
            "return" => GeneratorReturnReference,
            "throw" => GeneratorThrowReference,
            _ => TsValue.Void
        },
        TsFunctionValue bigInt when NativeBigInt.Read(bigInt, fieldName) is { } member => member,
        TsFunctionValue function when NativeString.ReadFactory(function, fieldName) is { } factory => factory,
        TsUint8ArrayValue bytesVal when fieldName is "length" or "byteLength" => TsValue.FromFloat64(bytesVal.Length),
        TsStringValue strVal when fieldName == "length" => TsValue.FromInt32(strVal.Value.Length),
        TsNull or TsVoid => TsValue.Null, // legacy lenient nullish receiver
        _ => TsValue.Void,
    };

    internal static bool StrictEquals(TsValue left, TsValue right)
    {
        // Even the same wrapper must obey IEEE equality for NaN.
        if (ReferenceEquals(left, right))
            return left switch
            {
                TsFloat32Value f32 => !float.IsNaN(f32.Value),
                TsFloat64Value f64 => !double.IsNaN(f64.Value),
                _ => true
            };
        if (left is TsNull && right is TsNull) return true;
        if (left is TsVoid && right is TsVoid) return true;
        if (left is TsNull or TsVoid || right is TsNull or TsVoid) return false;
        if (left is TsStringValue ls && right is TsStringValue rs) return ls.Value == rs.Value;
        if (left is TsBoolValue lb && right is TsBoolValue rb) return lb.Value == rb.Value;
        if (left is TsObjectValue lo && right is TsObjectValue ro) return ReferenceEquals(lo.Value, ro.Value);
        if (left is TsArrayValue la && right is TsArrayValue ra) return ReferenceEquals(la.Value, ra.Value);
        if (left is TsUint8ArrayValue && right is TsUint8ArrayValue) return ReferenceEquals(left, right);
        if (IsBigIntValue(left) || IsBigIntValue(right)) return IsBigIntValue(left) && IsBigIntValue(right) && NumericOps.Eq(left, right);
        if (IsNumericValue(left) && IsNumericValue(right)) return NumericOps.Eq(left, right);
        // Ciclo 10 (W, W-11): dos valores-función son iguales si tienen el
        // mismo nombre y comparten la misma instancia de capturas. LoadFunc
        // pasa captured: null -> el singleton Array.Empty compartido, así
        // que dos cargas del mismo nombre son iguales; MakeClosure pasa un
        // array nuevo por evaluación, así que dos lambdas distintas no lo son.
        if (TryGeneratorReference(left, out _) || TryGeneratorReference(right, out _) ||
            NativeString.IsIntrinsicReference(left) || NativeString.IsIntrinsicReference(right) ||
            NativeBigInt.IsReference(left) || NativeBigInt.IsReference(right) ||
            NativeString.IsFactoryReference(left) || NativeString.IsFactoryReference(right) ||
            NativeDate.IsStaticReference(left) || NativeDate.IsStaticReference(right) ||
            NativeDate.GetIntrinsicMethod(left) is { IsLocal: true } || NativeDate.GetIntrinsicMethod(right) is { IsLocal: true })
            return false; // intrinsic identity equality was handled above
        if (left is TsFunctionValue lf && right is TsFunctionValue rf)
            return lf.FunctionName == rf.FunctionName && ReferenceEquals(lf.Captured, rf.Captured);
        return false;
    }

    private static bool IsNumericValue(TsValue value) =>
        value is TsInt32Value or TsInt64Value or TsFloat32Value or TsFloat64Value or TsDecimalValue;

    private static bool IsBigIntValue(TsValue value) =>
        value is TsUInt64Value or TsBigIntValue;

    private void PopulateMap(TsMap map, TsValue[] args, BytecodeModule module, ExecutionContext ctx, CallFrame caller)
    {
        if (args.Length == 0 || args[0] is TsNull or TsVoid)
            return;

        void AddEntry(TsValue value, TsGeneratorValue? source = null)
        {
            switch (value)
            {
                case TsArrayValue pair:
                    map.Set(pair.Value.Get(0), pair.Value.Get(1));
                    return;
                case TsUint8ArrayValue bytes:
                    map.Set(Uint8ArrayOperations.ReadElement(bytes, TsValue.FromInt32(0)),
                        Uint8ArrayOperations.ReadElement(bytes, TsValue.FromInt32(1)));
                    return;
                case TsObjectValue obj:
                    var fields = obj.Value.Fields;
                    map.Set(fields.TryGetValue("0", out var key) ? key : TsValue.Void,
                        fields.TryGetValue("1", out var item) ? item : TsValue.Void);
                    return;
                case TsMapValue or TsSetValue or TsRegexValue or TsGeneratorValue or TsPromiseValue or TsFunctionValue:
                    // Native reference values have no indexed fields on this runtime.
                    map.Set(TsValue.Void, TsValue.Void);
                    return;
                default:
                    // Close only an invalid yielded entry, never mask a generator's
                    // own throw or resume it to fetch any later entries.
                    var error = NativeMap.TypeError("Map constructor entry must be an object");
                    if (source != null)
                    {
                        try { ResumeGenerator(source, module, ctx, caller, GeneratorResume.Return, TsValue.Void); }
                        catch (TsThrownException) { /* Preserve the original Map entry error. */ }
                    }
                    throw error;
            }
        }

        switch (args[0])
        {
            case TsArrayValue array:
                for (int i = 0; i < array.Value.Count; i++)
                {
                    CheckpointCancellation(ctx, i);
                    AddEntry(array.Value.Get(i));
                }
                return;
            case TsMapValue other:
                for (int i = 0; i < other.Value.Entries.Count; i++)
                {
                    CheckpointCancellation(ctx, i);
                    map.Set(other.Value.Entries[i].Key, other.Value.Entries[i].Value);
                }
                return;
            case TsSetValue set:
                for (int i = 0; i < set.Value.Entries.Count; i++)
                {
                    CheckpointCancellation(ctx, i);
                    AddEntry(set.Value.Entries[i]);
                }
                return;
            case TsStringValue text:
                if (text.Value.Length > 0)
                    AddEntry(TsValue.FromString(text.Value[..1]));
                return;
            case TsUint8ArrayValue bytes:
                if (bytes.Length > 0)
                    AddEntry(TsValue.FromInt32(bytes.Get(0)));
                return;
            case TsGeneratorValue generator:
                while (true)
                {
                    var yielded = (TsObjectValue)ResumeGenerator(generator, module, ctx, caller, GeneratorResume.Next, TsValue.Void);
                    if (yielded.Value.GetField("done") is TsBoolValue { Value: true })
                        return;
                    AddEntry(yielded.Value.GetField("value"), generator);
                }
            default:
                throw NativeMap.TypeError("Map constructor requires an iterable");
        }
    }

    private void PopulateSet(TsSet set, TsValue[] args, BytecodeModule module, ExecutionContext ctx, CallFrame caller)
    {
        if (args.Length == 0)
            return;

        switch (args[0])
        {
            case TsNull or TsVoid:
                return;
            case TsArrayValue array:
                for (int i = 0; i < array.Value.Count; i++)
                {
                    CheckpointCancellation(ctx, i);
                    set.Add(array.Value.Get(i));
                }
                return;
            case TsStringValue text:
                var values = MaterializeIterableValues(text, ctx, ordinary: false, debit: true);
                for (int i = 0; i < values.Count; i++)
                {
                    CheckpointCancellation(ctx, i);
                    set.Add(values.Get(i));
                }
                return;
            case TsSetValue source:
                for (int i = 0; i < source.Value.Entries.Count; i++)
                {
                    CheckpointCancellation(ctx, i);
                    set.Add(source.Value.Entries[i]);
                }
                return;
            case TsUint8ArrayValue bytes:
                for (int i = 0; i < bytes.Length; i++)
                {
                    CheckpointCancellation(ctx, i);
                    set.Add(TsValue.FromInt32(bytes.Get(i)));
                }
                return;
            case TsMapValue map:
                for (int i = 0; i < map.Value.Entries.Count; i++)
                {
                    CheckpointCancellation(ctx, i);
                    var entry = map.Value.Entries[i];
                    var pair = new TsArray(2);
                    pair.Add(entry.Key);
                    pair.Add(entry.Value);
                    set.Add(new TsArrayValue(pair));
                }
                return;
            case TsGeneratorValue generator:
                while (true)
                {
                    // Charge every attempt, including legacy resumes that bypass
                    // ExecuteFrameCore and the terminal done:true attempt.
                    ctx.IncrementInstruction();
                    ctx.CheckRecursionDepth();
                    ctx.CheckMemory();
                    ctx.CheckCancellation();
                    var step = (TsObjectValue)ResumeGenerator(generator, module, ctx, caller, GeneratorResume.Next, TsValue.Void);
                    if (step.Value.GetField("done") is TsBoolValue { Value: true })
                        return;
                    set.Add(step.Value.GetField("value"));
                }
            default:
                throw NativeSet.TypeError("Set constructor requires an iterable");
        }
    }

    private static bool UsesBigIntSemantics(TsValue left, TsValue right) =>
        left is TsBigIntValue || right is TsBigIntValue;

    private static BigInteger ShiftCount(TsValue value) =>
        value is TsBigIntValue or TsUInt64Value ? AsBigInteger(value) : AsInt32(value);

    private static BigInteger AsBigInteger(TsValue value) => value switch
    {
        TsInt32Value v => v.Value,
        TsInt64Value v => v.Value,
        TsUInt64Value v => v.Value,
        TsBigIntValue v => v.Value,
        TsFloat32Value v => new BigInteger(v.Value),
        TsFloat64Value v => new BigInteger(v.Value),
        TsDecimalValue v => new BigInteger(v.Value),
        TsBoolValue v => v.Value ? BigInteger.One : BigInteger.Zero,
        _ => BigInteger.Zero
    };

    private static string ToJsString(TsValue value) => value switch
    {
        TsVoid => "undefined",
        TsNull => "null",
        TsBoolValue v => v.Value ? "true" : "false",
        TsStringValue v => v.Value,
        TsBigIntValue v => v.Value.ToString(CultureInfo.InvariantCulture),
        TsFloat32Value f32 => TypeSharp.Syntax.NumberFormatting.ToJsString(f32.Value), // narrow, as before
        TsFloat64Value or TsInt32Value or TsInt64Value or TsUInt64Value or TsDecimalValue => Builtins.FormatNumberPrimitiveText(value),
        _ => value.ToString() ?? ""
    };


    private static CallFrame CreateCallFrame(BytecodeFunction function, CallFrame? caller,
        IReadOnlyList<TsValue> args, ExecutionContext ctx, IReadOnlyList<TsValue>? captured = null,
        TsValue? invocationReceiver = null)
    {
        // Existing qualified script methods receive the phantom arg 0. A
        // Map callback can override only the independent invocation receiver.
        var frame = new CallFrame(function, caller)
        {
            InvocationReceiver = invocationReceiver ??
                (args.Count > 0 && function.ParameterCount > 0 && function.Name.Contains("::", StringComparison.Ordinal)
                    ? args[0] : TsValue.Void),
        };
        int restIndex = function.RestParameterIndex;

        if (restIndex >= 0)
        {
            int fixedCount = Math.Min(restIndex, function.ParameterCount);
            for (int i = 0; i < fixedCount && i < args.Count && i < frame.Locals.Length; i++)
                frame.Locals[i] = args[i];

            if (restIndex < frame.Locals.Length)
            {
                int restCount = Math.Max(0, args.Count - restIndex);
                var rest = ctx.Heap.AllocateArray(restCount);
                for (int i = restIndex; i < args.Count; i++)
                    rest.Add(args[i]);
                frame.Locals[restIndex] = new TsArrayValue(rest);
            }
        }
        else
        {
            int count = Math.Min(args.Count, Math.Min(function.ParameterCount, frame.Locals.Length));
            for (int i = 0; i < count; i++)
                frame.Locals[i] = args[i];
        }

        if (captured != null)
        {
            // Closure environment boxes install right after the declared parameters.
            for (int j = 0; j < captured.Count; j++)
            {
                int slot = function.ParameterCount + j;
                if (slot < frame.Locals.Length)
                    frame.Locals[slot] = captured[j];
            }
        }

        return frame;
    }

    private NativeRegex.InvokeOwnMethod RegexOwnCall(BytecodeModule module, ExecutionContext context, CallFrame caller) =>
        (method, receiver) => InvokeCallable(method, [], module, context, caller, receiver);

    private Uint8ArrayOperations.Conversion Uint8ArrayConversion(BytecodeModule module, ExecutionContext ctx, CallFrame caller,
        bool checkAfterCall = false)
    {
        TsValue Own(TsFunctionValue method, TsValue receiver)
        {
            var result = InvokeCallable(method, [], module, ctx, caller, receiver);
            if (checkAfterCall || ctx.PendingUint8ArrayBytes != 0) Uint8ArrayOperations.CheckIngestionAllowance(ctx);
            return result;
        }

        bool Nominal(TsObjectValue source, bool text, out TsValue result, Action? step)
        {
            result = TsValue.Void;
            if (ctx.IsDisposed || module.Uint8SlotOrigins?.TryGetTargets(source.Value.Uint8SlotOrigin,
                out var valueMethod, out var textMethod) != true)
                return false;

            TsValue? Slot(bool useText)
            {
                step?.Invoke();
                if (source.Value.Fields.TryGetValue(useText ? "toString" : "valueOf", out var field))
                    return field is TsFunctionValue fn && IsUint8OwnCallable(fn, module)
                        ? Own(fn, source) : null;
                var exact = useText ? textMethod : valueMethod;
                if (exact == null)
                    return useText ? TsValue.FromString("[object Object]") : null;
                var converted = CallUint8ArraySourceMethod(exact, source, module, ctx, caller);
                if (checkAfterCall || ctx.PendingUint8ArrayBytes != 0) Uint8ArrayOperations.CheckIngestionAllowance(ctx);
                return converted;
            }

            if (Slot(text) is { } first && Uint8ArrayOperations.IsPrimitive(first))
                result = first;
            else if (Slot(!text) is { } second && Uint8ArrayOperations.IsPrimitive(second))
                result = second;
            else
                throw Uint8ArrayOperations.ScriptError("TypeError", "Cannot convert object to primitive value");
            return true;
        }

        return new(ctx, Own, Nominal);
    }

    private static bool IsUint8OwnCallable(TsFunctionValue method, BytecodeModule module) =>
        !method.FunctionName.EndsWith("::.ctor", StringComparison.Ordinal) &&
        module.FunctionIndex.TryGetValue(method.FunctionName, out int index) &&
        !module.Functions[index].IsAsync && !module.Functions[index].IsGenerator &&
        !Builtins.TryGet(method.FunctionName, out _);

    private Uint8ArrayOperations.ReadSourceProperty Uint8ArrayPropertyRead(BytecodeModule module,
        ExecutionContext ctx, CallFrame caller) => (source, key) =>
    {
        if (source.Value.Fields.TryGetValue(key, out var own)) return own;
        if (key != "length" || module.Uint8LengthOrigins?.GetGetter(source.Value.Uint8LengthOrigin) is not { } getter)
            return TsValue.Void;
        var result = CallUint8ArraySourceMethod(getter, source, module, ctx, caller);
        Uint8ArrayOperations.CheckIngestionAllowance(ctx);
        return result;
    };

    private TsValue CallUint8ArraySourceMethod(BytecodeFunction method, TsValue receiver, BytecodeModule module,
        ExecutionContext ctx, CallFrame caller)
    {
        _profile.RecordCall(module.Name, method.Name);
        var frame = CreateCallFrame(method, caller, [receiver], ctx, invocationReceiver: receiver);
        return ExecuteManagedFrame(method, frame, module, ctx);
    }

    private bool TryUint8ArrayMapHook(TsObjectValue source, bool text, BytecodeModule module,
        ExecutionContext ctx, CallFrame caller, out TsValue result)
    {
        result = TsValue.Void;
        if (source.Value.Fields.TryGetValue(text ? "toString" : "valueOf", out var own))
        {
            if (own is not TsFunctionValue method || !IsUint8OwnCallable(method, module))
                return false;
            result = InvokeCallable(method, [], module, ctx, caller, source);
            return true;
        }

        if (HasStringAllocationProof(source, module, ctx))
        {
            var proof = source.Value.MathHooks!;
            int target = text ? proof.ToStringTarget : proof.ValueOfTarget;
            if (target >= 0)
            {
                result = CallUint8ArraySourceMethod(module.Functions[target], source, module, ctx, caller);
                return true;
            }
        }

        // The pair is already guaranteed to be nonnumeric. No formatting is
        // necessary for a built-in string, but ordinary valueOf isn't primitive.
        if (text) return true;
        return Builtins.TryGetNativeDateTimestamp(source, out _);
    }

    private NativeDate.InvokeOwnMethod DateOwnCall(BytecodeModule module, ExecutionContext context, CallFrame caller) =>
        (method, receiver) => InvokeCallable(method, [], module, context, caller, receiver);

    private bool TryInvokeNativeDateOwn(string name, TsValue[] args, BytecodeModule module,
        ExecutionContext context, CallFrame caller, out TsValue result)
    {
        result = TsValue.Void;
        if (args.Length == 0 || !NativeDate.TryGetOwnMethod(args[0], name, out var slot))
            return false;

        var method = NativeDate.RequireOwnCallable(slot);
        result = InvokeCallable(method, args.Length == 1 ? [] : args.AsSpan(1).ToArray(),
            module, context, caller, args[0]);
        return true;
    }

    // Typed receiver-prefixed operands may opt into Date shadowing or the
    // three Uint8Array consumers below; other builtin ABIs stay unchanged.
    private TsValue InvokeSelectedBuiltin(string name, Func<TsValue[], TsValue> builtin, TsValue[] args,
        BytecodeModule module, ExecutionContext context, CallFrame caller, bool typedOperands = false)
    {
        // Array builtins mutate their first operand (push, unshift, splice and fill among them).
        if (args.Length > 0 && args[0] is TsArrayValue receiver)
            receiver.Value.ChargeGrowthTo(context.Heap);

        if (name == "BigInt")
            return InvokeBigInt(NativeBigInt.Root, args, module, context, caller);

        if (NativeUri.IsName(name))
            return NativeUri.Invoke(name, args, context);
        if (NativeUrlSearchParams.IsName(name))
            return NativeUrlSearchParams.Invoke(name, args, context);

        if (name == NativeJsonParse.Name)
            return NativeJsonParse.Parse(args, context, context.CanSelectObjectKeys(module));
        if (NativeObjectKeys.IsName(name))
            return context.CanSelectObjectKeys(module)
                ? NativeObjectKeys.InvokeNamed(name, args, context, AssignmentSetters(name, args, module, context, caller))
                : NativeObjectKeys.StandaloneFor(name[NativeObjectKeys.Prefix.Length..])(args);

        if (name == NativeRegex.TestName)
            return NativeRegex.TestBuiltin(args, RegexOwnCall(module, context, caller));

        if (typedOperands && NativeString.ConsumesContext(name))
            return InvokeSelectedStringMethod(name, builtin, args, module, context, caller);

        if (typedOperands && TryInvokeNativeDateOwn(name, args, module, context, caller, out var ownDateResult))
            return ownDateResult;

        // Only receiver-first typed byte calls opt into conversion at their consuming slots.
        if (typedOperands && args.Length > 0 && args[0] is TsUint8ArrayValue bytes)
        {
            switch (name)
            {
                case "Uint8Array::slice":
                    return Uint8ArrayOperations.Range(bytes, args, view: false, Uint8ArrayConversion(module, context, caller));
                case "Uint8Array::subarray":
                    return Uint8ArrayOperations.Range(bytes, args, view: true, Uint8ArrayConversion(module, context, caller));
                case "Uint8Array::set":
                    return Uint8ArrayOperations.Set(bytes, args, Uint8ArrayConversion(module, context, caller),
                        Uint8ArrayPropertyRead(module, context, caller));
                case "Uint8Array::at":
                    return Uint8ArrayOperations.At(bytes, args[1], Uint8ArrayConversion(module, context, caller));
                case "Uint8Array::includes":
                    return new TsBoolValue(Uint8ArrayOperations.Search(bytes, args, reverse: false,
                        Uint8ArrayConversion(module, context, caller)) >= 0);
                case "Uint8Array::indexOf":
                    return TsValue.FromInt32(Uint8ArrayOperations.Search(bytes, args, reverse: false,
                        Uint8ArrayConversion(module, context, caller)));
                case "Uint8Array::lastIndexOf":
                    return TsValue.FromInt32(Uint8ArrayOperations.Search(bytes, args, reverse: true,
                        Uint8ArrayConversion(module, context, caller)));
                case "Uint8Array::fill":
                    return Uint8ArrayOperations.Fill(bytes, args, Uint8ArrayConversion(module, context, caller));
                case "Uint8Array::copyWithin":
                    return Uint8ArrayOperations.CopyWithin(bytes, args, Uint8ArrayConversion(module, context, caller));
                case "Uint8Array::with":
                    return Uint8ArrayOperations.With(bytes, args, Uint8ArrayConversion(module, context, caller));
            }
        }

        if (Builtins.TryGetMathConsumption(name, out int consumes) && consumes != 0)
            return InvokeMathBuiltin(builtin, args, consumes, module, context, caller);

        return builtin(args);
    }

    private TsValue InvokeSelectedStringMethod(string name, Func<TsValue[], TsValue> builtin, TsValue[] args,
        BytecodeModule module, ExecutionContext context, CallFrame caller, bool nativeReference = false)
    {
        if (nativeReference && args.Length > 0 && IsLiveStringBox(args[0], context))
        {
            using var boxConversion = NewStringConversion(module, context, caller);
            args[0] = TsValue.FromString(boxConversion.ToText(args[0]));
            return NativeString.ConsumesContext(name) ? InvokeContextualString(boxConversion) : builtin(args);
        }
        if (context.IsDisposed || args.Length == 0 || args[0] is not TsStringValue || !NativeString.ConsumesContext(name))
            return builtin(args); // includes the existing receiver brand error and no hook execution
        using var conversion = NewStringConversion(module, context, caller);
        return InvokeContextualString(conversion);

        TsValue InvokeContextualString(NativeString.Conversion operation)
        {
            if (name != "String::replace" || args.Length < 2 || args[1] is not TsRegexValue)
                return NativeString.InvokeContextual(name, args, operation);
            return NativeString.InvokeContextual(name, args, operation, Admit, RegexOwnCall(module, context, caller));

            NativeString.RegexCallback? Admit(TsFunctionValue method)
            {
                if (LiveStringCallableTarget(method, module, context) is not { } target) return null;
                operation.Reserve(128);
                var captures = method.Captured;
                int ordinal = method.StringTargetOrdinal;
                return new NativeString.RegexCallback(method.StringDeclaredReceiver, positional =>
                {
                    // Recheck the admission, never reselect the target. The
                    // image/context tokens on this value are immutable.
                    if (context.IsDisposed || !ReferenceEquals(module.Functions[ordinal], target) ||
                        !target.MatchesStringCallableIdentity(method.StringTarget))
                        throw new InvalidOperationException("String hook requires a live allocation proof");
                    operation.Charge(1);
                    _profile.RecordCall(module.Name, target.Name);
                    var frame = CreateCallFrame(target, caller, positional, context, captures, TsValue.Void);
                    return ExecuteManagedFrame(target, frame, module, context);
                });
            }
        }
    }

    private static bool IsLiveStringBox(TsValue receiver, ExecutionContext context) =>
        receiver is TsObjectValue { Value.NativeStringBacking: not null } box && !context.IsDisposed &&
        ReferenceEquals(box.Value.NativeStringContext, context.MathIdentity);

    private static bool HasStringAllocationProof(TsObjectValue receiver, BytecodeModule module, ExecutionContext context) =>
        receiver.Value.MathHooks is { } brand && !context.IsDisposed &&
        ReferenceEquals(brand.Image, module.MathIdentity) && ReferenceEquals(brand.Context, context.MathIdentity);

    private static bool IsLiveStringLiteral(TsObjectValue receiver, BytecodeModule module, ExecutionContext context) =>
        !context.IsDisposed &&
        ReferenceEquals(receiver.Value.StringAllocationContext, context.MathIdentity) &&
        ReferenceEquals(receiver.Value.StringLiteralImage, module.MathIdentity);

    private static bool TryOrdinaryIndexPair(TsValue target, TsValue index, BytecodeModule module, ExecutionContext context,
        out TsObjectValue receiver, out TsObjectValue key)
    {
        receiver = null!;
        key = null!;
        if (target is not TsObjectValue obj || index is not TsObjectValue selector ||
            !CanUseOrdinaryIndexReceiver(obj, module, context) || !IsOrdinaryIndexLiteral(selector, module, context))
            return false;
        receiver = obj;
        key = selector;
        return true;
    }

    private bool HasOrdinaryIn(TsValue receiver, TsValue key, BytecodeModule module, ExecutionContext context, CallFrame frame)
    {
        if (receiver is not TsObjectValue literal || !CanUseOrdinaryIndexReceiver(literal, module, context))
            throw OrdinaryInTypeError("The 'in' operator requires a live ordinary object literal receiver");

        using var conversion = key switch
        {
            _ when IsMathPrimitive(key) => NativeString.Conversion.Create(context,
                static (_, _) => false, static (_, _) => throw new InvalidOperationException()),
            TsObjectValue obj when IsOrdinaryIndexLiteral(obj, module, context) =>
                NewOrdinaryIndexConversion(obj, module, context, frame),
            _ => throw OrdinaryInTypeError("The 'in' operator requires a represented property key"),
        };
        string name = conversion.ToText(key);
        if (literal.Value.Fields.ContainsKey(name))
            return true;

        // There is no modeled prototype chain here. Do not mistake an absent
        // own property for an absent standard Object.prototype property.
        if (name is "constructor" or "__proto__" or "toString" or "toLocaleString" or "valueOf" or
            "hasOwnProperty" or "isPrototypeOf" or "propertyIsEnumerable" or "__defineGetter__" or
            "__defineSetter__" or "__lookupGetter__" or "__lookupSetter__")
            throw OrdinaryInTypeError("The 'in' operator does not support inherited Object.prototype properties");

        return false;
    }

    private static TsThrownException OrdinaryInTypeError(string message)
    {
        var error = new TsObject("TypeError");
        error.SetField("name", TsValue.FromString("TypeError"));
        error.SetField("message", TsValue.FromString(message));
        return new TsThrownException(TsValue.FromObject(error));
    }

    internal static bool CanUseOrdinaryIndexReceiver(TsObjectValue value, BytecodeModule module, ExecutionContext context) =>
        IsOrdinaryIndexLiteral(value, module, context) &&
        // The old literal sentinel also goes through ordinary ctor lookup.
        !module.FunctionIndex.ContainsKey("Object::.ctor");

    private static bool IsOrdinaryIndexLiteral(TsObjectValue value, BytecodeModule module, ExecutionContext context) =>
        value.Value is { NativeStringBacking: null, NativeDateTimestamp: null, MathHooks: null, Uint8SlotOrigin: null } &&
        IsLiveStringLiteral(value, module, context);

    private NativeString.Conversion NewOrdinaryIndexConversion(TsObjectValue key, BytecodeModule module,
        ExecutionContext context, CallFrame caller) =>
        NativeString.Conversion.Create(context, (candidate, _) => ReferenceEquals(candidate, key),
            (candidate, textHint) => StringObjectPrimitive(candidate, textHint, module, context, caller));

    private static bool TryGetStringInheritedHooks(TsObjectValue receiver, BytecodeModule module, ExecutionContext context,
        out BytecodeFunction? value, out BytecodeFunction? text)
    {
        value = text = null;
        return !context.IsDisposed &&
            ReferenceEquals(receiver.Value.StringAllocationContext, context.MathIdentity) &&
            module.Uint8SlotOrigins?.TryGetTargets(receiver.Value.Uint8SlotOrigin, out value, out text) == true;
    }

    private NativeString.Conversion NewStringConversion(BytecodeModule module, ExecutionContext context, CallFrame caller,
        bool raw = false) =>
        NativeString.Conversion.Create(context, (receiver, admittedPair) =>
                IsLiveStringBox(receiver, context) ||
                HasStringAllocationProof(receiver, module, context) ||
                TryGetStringInheritedHooks(receiver, module, context, out _, out _) ||
                IsLiveStringLiteral(receiver, module, context) && (admittedPair ||
                    receiver.Value.Fields.ContainsKey("toString") || receiver.Value.Fields.ContainsKey("valueOf")),
            (receiver, textHint) => StringObjectPrimitive(receiver, textHint, module, context, caller), raw);

    private static bool IsStringHookTarget(BytecodeFunction target) =>
        !target.IsAsync && !target.IsGenerator && !target.Name.EndsWith("::.ctor", StringComparison.Ordinal);

    // Record the resolved target only at genuine managed callable creation.
    // LOAD_FUNC may instead select a builtin; MAKE_CLOSURE names its actual body.
    private static TsFunctionValue NewStringTrackableCallable(string name, TsValue[]? captured, BytecodeModule module,
        ExecutionContext context, bool closure)
    {
        if (!context.IsDisposed && (closure || !Builtins.TryGet(name, out _)) &&
            module.FunctionIndex.TryGetValue(name, out int ordinal) &&
            (uint)ordinal < (uint)module.Functions.Length &&
            module.Functions[ordinal] is { } target && target.Name == name && IsStringHookTarget(target))
        {
            context.Heap.AccountStringMetadata(3 * IntPtr.Size + 8);
            bool declaredReceiver = !closure && target.ParameterCount > 0 && target.Name.Contains("::", StringComparison.Ordinal);
            return new TsFunctionValue(name, captured, module.MathIdentity, context.MathIdentity, target.GetStringCallableIdentity(),
                ordinal, declaredReceiver);
        }
        return new TsFunctionValue(name, captured);
    }

    private static BytecodeFunction? LiveStringCallableTarget(TsFunctionValue method, BytecodeModule module, ExecutionContext context)
    {
        int ordinal = method.StringTargetOrdinal;
        if (context.IsDisposed || !ReferenceEquals(method.StringImage, module.MathIdentity) ||
            !ReferenceEquals(method.StringContext, context.MathIdentity) ||
            (uint)ordinal >= (uint)module.Functions.Length)
            return null;
        var target = module.Functions[ordinal];
        return target != null && target.MatchesStringCallableIdentity(method.StringTarget) && IsStringHookTarget(target) ? target : null;
    }

    private TsValue CallExactStringHook(BytecodeFunction target, TsObjectValue receiver, BytecodeModule module,
        ExecutionContext context, CallFrame caller, bool declared, TsValue[]? captured = null)
    {
        _profile.RecordCall(module.Name, target.Name);
        var frame = CreateCallFrame(target, caller, declared ? [receiver] : [], context, captured, receiver);
        return ExecuteManagedFrame(target, frame, module, context);
    }

    private TsValue StringObjectPrimitive(TsObjectValue receiver, bool textHint, BytecodeModule module,
        ExecutionContext context, CallFrame caller)
    {
        bool boxed = IsLiveStringBox(receiver, context);
        var legacy = HasStringAllocationProof(receiver, module, context) ? receiver.Value.MathHooks : null;
        bool literal = legacy == null && IsLiveStringLiteral(receiver, module, context);
        if (!boxed && legacy == null && !literal && !TryGetStringInheritedHooks(receiver, module, context, out _, out _))
            throw new InvalidOperationException("String hook requires a live allocation proof");

        for (int i = 0; i < 2; i++)
        {
            context.CheckCancellation();
            context.IncrementInstruction();
            bool text = (i == 0) == textHint;
            string selector = text ? "toString" : "valueOf";
            TsValue result;
            if (receiver.Value.Fields.TryGetValue(selector, out var own))
            {
                // Presence shadows the matching inherited/default slot even
                // for undefined, noncallable and unsupported callables.
                if (own is not TsFunctionValue method) continue;
                if (boxed && NativeString.IsBackingReference(method))
                    result = NativeString.BackingWithReceiver(receiver);
                else if (legacy != null)
                {
                    // Keep the historical own-call rule only for the old exact proof.
                    if (method.FunctionName.EndsWith("::.ctor", StringComparison.Ordinal) ||
                        !module.FunctionIndex.TryGetValue(method.FunctionName, out int index) ||
                        module.Functions[index].IsAsync || module.Functions[index].IsGenerator ||
                        Builtins.TryGet(method.FunctionName, out _))
                        continue;
                    result = InvokeCallable(method, [], module, context, caller, receiver);
                }
                else
                {
                    if (LiveStringCallableTarget(method, module, context) is not { } target) continue;
                    // Execute the exact authenticated callable; general dispatch
                    // could instead reselect a builtin or a host by display name.
                    result = CallExactStringHook(target, receiver, module, context, caller,
                        method.StringDeclaredReceiver, method.Captured);
                }
            }
            else
            {
                if (boxed) return NativeString.BackingWithReceiver(receiver);
                BytecodeFunction? target = null;
                if (legacy != null)
                {
                    int ordinal = text ? legacy.ToStringTarget : legacy.ValueOfTarget;
                    if (ordinal >= 0)
                    {
                        if ((uint)ordinal >= (uint)module.Functions.Length)
                            throw new BytecodeVerificationException("Invalid proven String hook target");
                        target = module.Functions[ordinal];
                    }
                }
                else if (!literal)
                {
                    if (!TryGetStringInheritedHooks(receiver, module, context, out var inheritedValue, out var inheritedText))
                        throw new InvalidOperationException("String hook requires a live allocation proof");
                    target = text ? inheritedText : inheritedValue;
                }
                if (target == null)
                {
                    if (text) return TsValue.FromString("[object Object]");
                    continue; // ordinary default valueOf yields the object, not a primitive
                }
                result = CallExactStringHook(target, receiver, module, context, caller, declared: true);
            }

            NativeString.Conversion.CheckActiveSpace(context);
            if (IsMathPrimitive(result)) return result;
            // A nonprimitive return never starts another conversion of its own.
        }
        throw Builtins.ArrayScriptError("TypeError", "Cannot convert object to primitive value");
    }

    private TsValue InvokeMathBuiltin(Func<TsValue[], TsValue> builtin, TsValue[] args, int consumes,
        BytecodeModule module, ExecutionContext context, CallFrame caller)
    {
        int count = consumes < 0 ? args.Length : Math.Min(consumes, args.Length);
        bool needsContext = false;
        for (int i = 0; i < count; i++)
            needsContext |= args[i] is TsObjectValue or TsArrayValue or TsUint8ArrayValue;
        if (!needsContext)
            return builtin(args); // the unchanged primitive-only path (including its BigInt errors)

        // Only relevant arguments can invoke coercion or allocate a temporary slot.
        long pending = 64 + 48L * count; // array slots plus boxed normalized numeric wrappers
        CheckMathSpace(context, pending);
        var converted = new TsValue[count];
        for (int i = 0; i < count; i++)
        {
            double n = args[i] switch
            {
                TsObjectValue obj => Builtins.ConvertMathPrimitive(MathObjectPrimitive(obj, false, module, context, caller, pending)),
                TsArrayValue or TsUint8ArrayValue => new MathJoin(this, module, context, caller, pending).Number(args[i]),
                var other => Builtins.ConvertMathPrimitive(other)
            };
            CheckMathSpace(context, pending);
            converted[i] = TsValue.FromFloat64(n);
        }
        return builtin(converted);
    }

    private static bool IsMathPrimitive(TsValue value) => value is TsNull or TsVoid or TsBoolValue or TsStringValue or
        TsInt32Value or TsInt64Value or TsUInt64Value or TsFloat32Value or TsFloat64Value or TsDecimalValue or TsBigIntValue;

    private TsValue MathObjectPrimitive(TsObjectValue receiver, bool stringHint, BytecodeModule module,
        ExecutionContext context, CallFrame caller, long pending)
    {
        for (int i = 0; i < 2; i++)
        {
            bool text = (i == 0) == stringHint;
            string selector = text ? "toString" : "valueOf";
            TsValue result;
            if (receiver.Value.Fields.TryGetValue(selector, out var own))
            {
                // Presence, not truthiness: even undefined suppresses a fallback.
                if (own is not TsFunctionValue method)
                    continue;
                result = InvokeCallable(method, [], module, context, caller, receiver);
            }
            else if (receiver.Value.MathHooks is { } brand && !context.IsDisposed &&
                ReferenceEquals(brand.Image, module.MathIdentity) && ReferenceEquals(brand.Context, context.MathIdentity) &&
                (text ? brand.ToStringTarget : brand.ValueOfTarget) is int target && target >= 0)
            {
                var fn = module.Functions[target];
                _profile.RecordCall(module.Name, fn.Name);
                var frame = CreateCallFrame(fn, caller, [receiver], context, invocationReceiver: receiver);
                result = ExecuteManagedFrame(fn, frame, module, context);
            }
            else if (text)
            {
                if (NativeDate.TryGetTimestamp(receiver, out double time))
                {
                    // A Date's absent toString fallback is nonnumeric (also in a join).
                    // ISO is existing Date formatting, not Date constructor parsing or its join projection.
                    CheckMathSpace(context, pending + 1024);
                    return TsValue.FromString(double.IsNaN(time) ? "Invalid Date" : NativeDate.FormatIso(time));
                }
                return TsValue.FromString("[object Object]");
            }
            else if (NativeDate.TryGetTimestamp(receiver, out _))
            {
                return NativeDate.ValueOfMethod.Invoke(receiver);
            }
            else continue; // ordinary default valueOf returns the object itself

            CheckMathSpace(context, pending);
            if (IsMathPrimitive(result))
                return result;
            // Only a primitive wins; no recursive conversion of the hook's object result.
        }
        throw Builtins.ArrayScriptError("TypeError", "Cannot convert object to primitive value");
    }

    private static void CheckMathSpace(ExecutionContext context, long needed)
    {
        long limit = Math.Min(context.Heap.MaxBytes, context.Limits.MaximumMemoryBytes);
        long used = context.Heap.LogicalBytes;
        if (used > limit || needed > limit - used)
            throw new InvalidOperationException("Memory limit exceeded while joining Math argument");
    }

    // Math-only bounded iterative join. Snapshot each active array's length,
    // re-read each slot at consumption time, and keep cycles local to the active path.
    private ref struct MathJoin(Interpreter interpreter, BytecodeModule module, ExecutionContext context,
        CallFrame caller, long allocated)
    {
        private struct Level(TsArray array)
        {
            internal readonly TsArray Array = array;
            internal readonly int Count = array.Count;
            internal int Index = 0;
        }
        private char[]? _text;
        private Level[]? _levels;
        private int _length, _depth;
        private long _allocated = allocated;

        internal double Number(TsValue start)
        {
            AppendElement(start);
            while (_depth != 0)
            {
                TsValue element;
                {
                    Charge(1);
                    ref var level = ref _levels![_depth - 1];
                    if (level.Index == level.Count)
                    {
                        level = default;
                        _depth--;
                        continue;
                    }

                    int index = level.Index++;
                    if (index != 0) Append(",");
                    element = level.Array.Get(index);
                }
                AppendElement(element);
            }
            Charge(_length);
            return EcmaNumberText.Parse(_text.AsSpan(0, _length));
        }

        private void AppendElement(TsValue value)
        {
            Charge(1);
            switch (value)
            {
                case TsNull or TsVoid: break; // hole, explicit null, and undefined are empty elements
                case TsArrayValue array:
                    for (int i = _depth - 1; i >= 0; i--)
                    {
                        Charge(1);
                        if (ReferenceEquals(array.Value, _levels![i].Array))
                            return;
                    }
                    if (_depth == (_levels?.Length ?? 0))
                    {
                        int size = Growth(_depth, _depth + 1);
                        Reserve(64 + size * 24L);
                        Charge(_depth);
                        Array.Resize(ref _levels, size);
                    }
                    _levels![_depth++] = new Level(array.Value);
                    break;
                case TsUint8ArrayValue bytes:
                    for (int i = 0; i < bytes.Length; i++)
                    {
                        Charge(1);
                        if (i != 0) Append(",");
                        AppendNumber(bytes.Get(i));
                    }
                    break;
                case TsObjectValue obj:
                    AppendScalar(interpreter.MathObjectPrimitive(obj, true, module, context, caller, _allocated));
                    break;
                default:
                    AppendScalar(value);
                    break;
            }
        }

        private void AppendScalar(TsValue value)
        {
            switch (value)
            {
                case TsVoid: Append("undefined"); break;
                case TsNull: Append("null"); break;
                case TsStringValue s: Append(s.Value); break;
                case TsBoolValue b: Append(b.Value ? "true" : "false"); break;
                case TsInt32Value n: AppendNumber(n.Value); break;
                case TsInt64Value n: AppendNumber(n.Value); break;
                case TsUInt64Value n: AppendNumber(n.Value); break;
                case TsFloat32Value n: AppendDouble(n.Value); break;
                case TsFloat64Value n: AppendDouble(n.Value); break;
                case TsDecimalValue n: AppendDouble((double)n.Value); break;
                case TsBigIntValue n:
                    long bits = n.Value.GetBitLength();
                    if (bits > EngineCeilings.MaxBigIntBits)
                        throw EngineCeilings.BigIntTooLarge();
                    long digits = bits / 3 + 3;
                    Charge(bits + 1 + (bits / 32) * (bits / 32));
                    Reserve(64 + 32 * digits); // bounded decimal formatting scratch
                    EnsureChars((int)digits);
                    if (!n.Value.TryFormat(_text.AsSpan(_length), out int used, default, CultureInfo.InvariantCulture))
                        throw new InvalidOperationException("Math BigInt text exceeded its checked bound");
                    Charge(used);
                    _length += used;
                    break;
                default: Append("[object Object]"); break; // represented nonnumeric defaults, never CLR ToString
            }
        }

        private void AppendDouble(double value)
        {
            // Reuse the existing ES canonical binary64 text conversion. Its
            // scratch is bounded independently of the array or user text.
            Reserve(1024);
            Charge(32);
            Append(Uint8ArrayOperations.CanonicalNumberText(value));
        }

        private void AppendNumber<T>(T value) where T : ISpanFormattable
        {
            Span<char> text = stackalloc char[32];
            if (!value.TryFormat(text, out int count, default, CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Math numeric text exceeded its fixed buffer");
            Append(text[..count]);
        }

        private void Append(scoped ReadOnlySpan<char> text)
        {
            if (text.IsEmpty) return;
            Charge(text.Length);
            EnsureChars(text.Length);
            text.CopyTo(_text.AsSpan(_length));
            _length += text.Length;
        }

        private void EnsureChars(int additional)
        {
            long needed = (long)_length + additional;
            if (needed <= (_text?.Length ?? 0)) return;
            EngineCeilings.StringLength(needed);
            int size = Growth(_text?.Length ?? 0, (int)needed);
            Reserve(64 + sizeof(char) * (long)size);
            Charge(_length);
            Array.Resize(ref _text, size);
        }

        private static int Growth(int old, int min) =>
            (int)Math.Max(min, Math.Min(Array.MaxLength, Math.Max(8L, (long)old * 2)));

        private void Reserve(long bytes)
        {
            CheckMathSpace(context, _allocated + bytes);
            _allocated += bytes;
        }

        private void Charge(long count)
        {
            context.CheckCancellation();
            long used = context.InstructionCount, limit = context.Limits.MaximumInstructions;
            if (used > limit || count > limit - used)
                throw new InvalidOperationException("Execution limit exceeded");
            context.InstructionCount = used + count;
        }
    }

    private static TsValue AddOrdinaryPlus(TsValue left, TsValue right, OrdinaryPlusFallback fallback)
    {
        // String + bigint-class concatenates with the bigint's decimal text ("a" + 5n === "a5").
        if ((left is TsStringValue && NumericOps.IsBig(right)) || (NumericOps.IsBig(left) && right is TsStringValue))
            return TsValue.FromString(EngineCeilings.Concat(BigText(left), BigText(right)));
        if (fallback != OrdinaryPlusFallback.Concat && (NumericOps.IsBig(left) || NumericOps.IsBig(right)) && !(left is TsStringValue || right is TsStringValue) && (NumericOps.IsNumber(left) || NumericOps.IsBig(left)) && (NumericOps.IsNumber(right) || NumericOps.IsBig(right)))
            return NumericOps.Arith(NumericOps.DynKind.Add, left, right);
        if (IsOrdinaryPlusPrimitive(left) && IsOrdinaryPlusPrimitive(right))
        {
            if (left is TsStringValue || right is TsStringValue)
                return TsValue.FromString(EngineCeilings.Concat(PrimitiveText(left), PrimitiveText(right)));
            return NumericOps.Arith(NumericOps.DynKind.Add, left, right);
        }

        // Exact legacy expressions: do not apply new coercions to objects,
        // Boolean/null/void, BigInt or explicit host widths.
        return fallback switch
        {
            OrdinaryPlusFallback.Int64 => TsValue.FromInt64(AsInt64(left) + AsInt64(right)),
            OrdinaryPlusFallback.Float64 => TsValue.FromFloat64(AsFloat64(left) + AsFloat64(right)),
            OrdinaryPlusFallback.Concat => TsValue.FromString(EngineCeilings.Concat(ToJsString(left), ToJsString(right))),
            _ => throw new InvalidOperationException("Invalid ordinary plus fallback")
        };

        static bool IsOrdinaryPlusPrimitive(TsValue value) =>
            value is TsStringValue or TsInt32Value or TsInt64Value or TsFloat32Value or TsFloat64Value or TsDecimalValue;
        static string PrimitiveText(TsValue value) =>
            value is TsStringValue text ? text.Value : Builtins.FormatNumberPrimitiveText(value);
        static string BigText(TsValue value) =>
            value is TsStringValue text ? text.Value : NumericOps.BigOf(value).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private TsValue InvokeNumberBuiltin(NumberSiteKind kind, TsValue[] args, BytecodeModule module,
        ExecutionContext context, CallFrame caller)
    {
        TsValue first = args.Length == 0 ? TsValue.Void : args[0];
        if (kind == NumberSiteKind.CallNumber)
            return TsValue.FromFloat64(args.Length == 0 ? 0d :
                Builtins.ConvertNumberPrimitive(NumberPrimitive(first, false, module, context, caller, 0)));

        string text = ParserText(NumberPrimitive(first, true, module, context, caller, 0));
        if (kind == NumberSiteKind.ParseFloat)
            return Builtins.ParseNumberFloatText(text);

        // Converting the radix is observable even if the text will not parse.
        long pending = 64 + 2L * text.Length;
        var radix = NumberPrimitive(args.Length > 1 ? args[1] : TsValue.Void, false, module, context, caller, pending);
        return Builtins.ParseNumberIntText(text, radix);

        string ParserText(TsValue value) => value is TsBigIntValue
            ? new NumberJoin(this, module, context, caller, 0).Text(value)
            : Builtins.FormatNumberPrimitiveText(value);
    }

    private TsValue NumberPrimitive(TsValue value, bool stringHint, BytecodeModule module,
        ExecutionContext context, CallFrame caller, long liveBytes) => value switch
    {
        TsObjectValue box when IsLiveStringBox(box, context) => StringObjectPrimitive(box, stringHint, module, context, caller),
        TsObjectValue obj => NumberObjectPrimitive(obj, stringHint, module, context, caller, liveBytes),
        TsArrayValue or TsUint8ArrayValue => TsValue.FromString(new NumberJoin(this, module, context, caller, liveBytes).Text(value)),
        _ => value
    };

    private TsValue NumberObjectPrimitive(TsObjectValue receiver, bool stringHint, BytecodeModule module,
        ExecutionContext context, CallFrame caller, long pending)
    {
        for (int i = 0; i < 2; i++)
        {
            bool text = (i == 0) == stringHint;
            string selector = text ? "toString" : "valueOf";
            TsValue result;
            if (receiver.Value.Fields.TryGetValue(selector, out var own))
            {
                // Presence, not truthiness: even undefined suppresses a fallback.
                if (own is not TsFunctionValue method)
                    continue;
                result = InvokeCallable(method, [], module, context, caller, receiver);
            }
            else if (receiver.Value.MathHooks is { } brand && !context.IsDisposed &&
                ReferenceEquals(brand.Image, module.MathIdentity) && ReferenceEquals(brand.Context, context.MathIdentity) &&
                (text ? brand.ToStringTarget : brand.ValueOfTarget) is int target && target >= 0)
            {
                var fn = module.Functions[target];
                _profile.RecordCall(module.Name, fn.Name);
                var frame = CreateCallFrame(fn, caller, [receiver], context, invocationReceiver: receiver);
                result = ExecuteManagedFrame(fn, frame, module, context);
            }
            else if (text)
            {
                if (NativeDate.TryGetTimestamp(receiver, out double time))
                {
                    CheckNumberSpace(context, pending + 1024);
                    return TsValue.FromString(NativeDate.NumberParserPrefix(time));
                }
                return TsValue.FromString("[object Object]");
            }
            else if (NativeDate.TryGetTimestamp(receiver, out _))
            {
                return NativeDate.ValueOfMethod.Invoke(receiver);
            }
            else continue; // ordinary default valueOf returns the object itself

            CheckNumberSpace(context, pending);
            if (IsMathPrimitive(result))
                return result;
            // Only a primitive wins; no recursive conversion of the hook's object result.
        }
        throw Builtins.ArrayScriptError("TypeError", "Cannot convert object to primitive value");
    }

    private static void CheckNumberSpace(ExecutionContext context, long needed)
    {
        long limit = Math.Min(context.Heap.MaxBytes, context.Limits.MaximumMemoryBytes);
        long used = context.Heap.LogicalBytes;
        if (used > limit || needed > limit - used)
            throw new InvalidOperationException("Memory limit exceeded while coercing Number argument");
    }

    // Bounded iterative numeric-conversion join. Snapshot each active array's length,
    // re-read each slot at consumption time, and keep cycles local to the active path.
    private ref struct NumberJoin(Interpreter interpreter, BytecodeModule module, ExecutionContext context,
        CallFrame caller, long allocated, bool bigInt = false)
    {
        private struct Level(TsArray array)
        {
            internal readonly TsArray Array = array;
            internal readonly int Count = array.Count;
            internal int Index = 0;
        }
        private char[]? _text;
        private Level[]? _levels;
        private int _length, _depth;
        private long _allocated = allocated;

        internal string Text(TsValue start)
        {
            if (start is TsArrayValue or TsUint8ArrayValue)
                AppendElement(start);
            else
                AppendScalar(start);
            while (_depth != 0)
            {
                TsValue element;
                {
                    Charge(1);
                    ref var level = ref _levels![_depth - 1];
                    if (level.Index == level.Count)
                    {
                        level = default;
                        _depth--;
                        continue;
                    }

                    int index = level.Index++;
                    if (index != 0) Append(",");
                    element = level.Array.Get(index);
                }
                AppendElement(element);
            }
            Charge(_length);
            Reserve(64 + sizeof(char) * (long)_length);
            return _length == 0 ? string.Empty : new string(_text.AsSpan(0, _length));
        }

        private void AppendElement(TsValue value)
        {
            Charge(1);
            switch (value)
            {
                case TsNull or TsVoid: break; // hole, explicit null, and undefined are empty elements
                case TsArrayValue array:
                    for (int i = _depth - 1; i >= 0; i--)
                    {
                        Charge(1);
                        if (ReferenceEquals(array.Value, _levels![i].Array))
                            return;
                    }
                    if (_depth == (_levels?.Length ?? 0))
                    {
                        int size = Growth(_depth, _depth + 1);
                        Reserve(64 + size * 24L);
                        Charge(_depth);
                        Array.Resize(ref _levels, size);
                    }
                    _levels![_depth++] = new Level(array.Value);
                    break;
                case TsUint8ArrayValue bytes:
                    for (int i = 0; i < bytes.Length; i++)
                    {
                        Charge(1);
                        if (i != 0) Append(",");
                        AppendNumber(bytes.Get(i));
                    }
                    break;
                case TsObjectValue obj:
                    if (!bigInt)
                    {
                        AppendScalar(interpreter.NumberObjectPrimitive(obj, true, module, context, caller, _allocated));
                        break;
                    }
                    // User code can reenter BigInt while this join still owns its
                    // buffers. Keep them visible to nested budget checks.
                    context.PendingBigIntBytes += _allocated;
                    TsValue primitive;
                    try { primitive = interpreter.BigIntObjectPrimitive(obj, true, module, context, caller); }
                    finally { context.PendingBigIntBytes -= _allocated; }
                    AppendScalar(primitive);
                    break;
                default:
                    AppendScalar(value);
                    break;
            }
        }

        private void AppendScalar(TsValue value)
        {
            switch (value)
            {
                case TsVoid: Append("undefined"); break;
                case TsNull: Append("null"); break;
                case TsStringValue s: Append(s.Value); break;
                case TsBoolValue b: Append(b.Value ? "true" : "false"); break;
                case TsInt32Value n: AppendNumber(n.Value); break;
                case TsInt64Value n: AppendNumber(n.Value); break;
                case TsUInt64Value n: AppendNumber(n.Value); break;
                case TsFloat32Value n: AppendDouble(n.Value); break;
                case TsFloat64Value n: AppendDouble(n.Value); break;
                case TsDecimalValue n: AppendDouble((double)n.Value); break;
                case TsBigIntValue n:
                    long bits = n.Value.GetBitLength();
                    if (bits > EngineCeilings.MaxBigIntBits)
                        throw EngineCeilings.BigIntTooLarge();
                    long digits = bits / 3 + 3;
                    Charge(bits + 1 + (bits / 32) * (bits / 32));
                    Reserve(64 + 32 * digits); // bounded decimal formatting scratch
                    EnsureChars((int)digits);
                    if (!n.Value.TryFormat(_text.AsSpan(_length), out int used, default, CultureInfo.InvariantCulture))
                        throw new InvalidOperationException("Number BigInt text exceeded its checked bound");
                    Charge(used);
                    _length += used;
                    break;
                default: Append("[object Object]"); break; // represented nonnumeric defaults, never CLR ToString
            }
        }

        private void AppendDouble(double value)
        {
            // Reuse the existing ES canonical binary64 text conversion. Its
            // scratch is bounded independently of the array or user text.
            Reserve(1024);
            Charge(32);
            Append(Uint8ArrayOperations.CanonicalNumberText(value));
        }

        private void AppendNumber<T>(T value) where T : ISpanFormattable
        {
            Span<char> text = stackalloc char[32];
            if (!value.TryFormat(text, out int count, default, CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Number numeric text exceeded its fixed buffer");
            Append(text[..count]);
        }

        private void Append(scoped ReadOnlySpan<char> text)
        {
            if (text.IsEmpty) return;
            Charge(text.Length);
            EnsureChars(text.Length);
            text.CopyTo(_text.AsSpan(_length));
            _length += text.Length;
        }

        private void EnsureChars(int additional)
        {
            long needed = (long)_length + additional;
            if (needed <= (_text?.Length ?? 0)) return;
            EngineCeilings.StringLength(needed);
            int size = Growth(_text?.Length ?? 0, (int)needed);
            Reserve(64 + sizeof(char) * (long)size);
            Charge(_length);
            Array.Resize(ref _text, size);
        }

        private static int Growth(int old, int min) =>
            (int)Math.Max(min, Math.Min(Array.MaxLength, Math.Max(8L, (long)old * 2)));

        private void Reserve(long bytes)
        {
            if (bigInt)
                CheckBigIntSpace(context, _allocated + bytes);
            else
                CheckNumberSpace(context, _allocated + bytes);
            _allocated += bytes;
        }

        private void Charge(long count)
        {
            context.CheckCancellation();
            long used = context.InstructionCount, limit = context.Limits.MaximumInstructions;
            if (used > limit || count > limit - used)
                throw new InvalidOperationException("Execution limit exceeded");
            context.InstructionCount = used + count;
        }
    }

    // Invokes any callable value (module function, closure, builtin, host
    // function). Shared by CALL_DYNAMIC and the higher-order array intrinsics.
    internal TsValue InvokeCallable(TsValue calleeValue, TsValue[] args, BytecodeModule module,
        ExecutionContext ctx, CallFrame caller, TsValue? invocationReceiver = null, bool generatorMemberReference = false) =>
        InvokeCallableCore(calleeValue, args, module, ctx, caller, invocationReceiver, generatorMemberReference, ordinaryDynamic: false);

    private TsValue InvokeStringValue(ReadOnlySpan<TsValue> args, BytecodeModule module,
        ExecutionContext context, CallFrame caller)
    {
        using var conversion = NewStringConversion(module, context, caller);
        return NativeString.ConvertValue(args, conversion);
    }

    private bool TryInvokeStringCallable(TsValue callable, ReadOnlySpan<TsValue> args, BytecodeModule module,
        ExecutionContext context, CallFrame caller, out TsValue result)
    {
        if (!context.IsDisposed && ReferenceEquals(callable, NativeString.Root))
        {
            result = InvokeStringValue(args, module, context, caller);
            return true;
        }
        result = TsValue.Void;
        if (!NativeString.IsFactoryReference(callable)) return false;
        if (NativeString.IsRawReference(callable))
        {
            using var rawConversion = NewStringConversion(module, context, caller, raw: true);
            result = NativeString.InvokeRaw(args, rawConversion,
                receiver => IsLiveStringBox(receiver, context) ? receiver.Value.NativeStringBacking : null,
                receiver =>
                {
                    if (context.IsDisposed ||
                        module.Uint8LengthOrigins?.GetGetter(receiver.Value.Uint8LengthOrigin) is not { } getter)
                        return TsValue.Void;
                    var length = CallUint8ArraySourceMethod(getter, receiver, module, context, caller);
                    rawConversion.Charge(0);
                    rawConversion.Reserve(0);
                    return length;
                });
            return true;
        }

        using var conversion = NewStringConversion(module, context, caller);
        result = NativeString.InvokeFactory(callable, args, conversion);
        return true;
    }

    private static TsObject? PlainTypedDotReceiver(TsValue value) =>
        value is TsObjectValue { Value: { NativeStringBacking: null, NativeDateTimestamp: null } obj } ? obj : null;

    private TsValue InvokeResolvedTaggedMethod(BytecodeFunction body, TsValue receiver, TsValue[] args, TsValue[]? captured,
        BytecodeModule module, ExecutionContext ctx, CallFrame caller, bool getter = false, object? typedDotGetter = null)
    {
        _profile.RecordCall(module.Name, body.Name);
        var positional = new TsValue[args.Length + 1];
        positional[0] = receiver;
        Array.Copy(args, 0, positional, 1, args.Length);
        var frame = CreateCallFrame(body, caller, positional, ctx, captured, receiver);
        frame.IsTaggedGetterLookup = getter;
        frame.TypedDotGetterImage = typedDotGetter;
        return body.IsGenerator ? new TsGeneratorValue(module, frame) : ExecuteManagedFrame(body, frame, module, ctx);
    }

    private TsValue InvokeCallableCore(TsValue calleeValue, TsValue[] args, BytecodeModule module,
        ExecutionContext ctx, CallFrame caller, TsValue? invocationReceiver, bool generatorMemberReference, bool ordinaryDynamic,
        bool preserveDeclaredDetachment = false)
    {
        if (calleeValue is not TsFunctionValue fnValue)
        {
            if (calleeValue is TsVoid { TdzName: { } tdz }) throw Builtins.TdzError(tdz);
            throw new InvalidOperationException($"Value '{calleeValue}' is not callable");
        }

        // RT-97: a method value names a script function, also under a builtin's name.
        if (fnValue.IsMethodValue && module.FunctionIndex.TryGetValue(fnValue.FunctionName, out int methodOrdinal))
        {
            var method = module.Functions[methodOrdinal];
            _profile.RecordCall(module.Name, method.Name);
            var self = (preserveDeclaredDetachment ? null : invocationReceiver) ?? TsValue.Void;
            var methodFrame = CreateCallFrame(method, caller, [self, .. args], ctx, null, self);
            return method.IsGenerator
                ? new TsGeneratorValue(module, methodFrame)
                : ExecuteManagedFrame(method, methodFrame, module, ctx);
        }

        if (NativeBigInt.IsReference(fnValue))
            return InvokeBigInt(fnValue, args, module, ctx, caller);

        if (NativeDate.IsStaticReference(fnValue))
            return NativeDate.InvokeStatic(fnValue, ctx, args, DateOwnCall(module, ctx, caller));

        if (TryInvokeStringCallable(fnValue, args, module, ctx, caller, out var stringResult))
            return stringResult;

        if (TryGeneratorReference(fnValue, out var generatorMethod))
            return InvokeGeneratorMember(generatorMemberReference ? invocationReceiver : null, generatorMethod, args.Length == 0 ? TsValue.Void : args[0],
                module, ctx, caller);

        if (NativeRegex.IsExecReference(fnValue))
            return NativeRegex.Exec(invocationReceiver, args.Length > 0 ? args[0] : TsValue.Void, ctx);

        if (NativeRegex.IsIntrinsicReference(fnValue))
            return NativeRegex.TestWithReceiver(invocationReceiver, args, RegexOwnCall(module, ctx, caller));

        if (NativeDate.GetIntrinsicMethod(fnValue) is { } dateMethod)
            return dateMethod.IsMutator
                ? dateMethod.Invoke(ctx, invocationReceiver ?? TsValue.Void, args, DateOwnCall(module, ctx, caller))
                : dateMethod.Invoke(invocationReceiver ?? TsValue.Void);

        if (NativeString.IsBackingReference(fnValue))
            return NativeString.BackingWithReceiver(invocationReceiver);

        if (NativeString.IsMethod(fnValue.FunctionName))
        {
            // Only a reference from the native registry gets native semantics.
            // An already-resolved managed own value with the same display name
            // is still managed (do not reselect by spelling for a real box).
            if (!NativeString.IsIntrinsicReference(fnValue) &&
                invocationReceiver is TsObjectValue box && IsLiveStringBox(box, ctx) &&
                LiveStringCallableTarget(fnValue, module, ctx) is { } target)
            {
                _profile.RecordCall(module.Name, target.Name);
                var positional = fnValue.StringDeclaredReceiver ? [box, .. args] : args;
                var frame = CreateCallFrame(target, caller, positional, ctx, fnValue.Captured, box);
                return ExecuteManagedFrame(target, frame, module, ctx);
            }
            return NativeString.InvokeReference(fnValue, invocationReceiver, args,
                (name, builtin, prefixed) => InvokeSelectedStringMethod(name, builtin, prefixed, module, ctx, caller, nativeReference: true));
        }

        // Ciclo 10 (W, W-10): una clase no se invoca sin `new`. `NewObject`
        // no pasa por aquí (construye el frame del ctor directamente), así
        // que ningún camino legítimo trae un "::.ctor" a esta función.
        if (fnValue.FunctionName.EndsWith("::.ctor", StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"Class constructor '{fnValue.FunctionName[..^7]}' cannot be invoked without 'new'");

        // Native Set/Map use a separate receiver channel. A positional value
        // may never stand in for a receiver omitted by a detached invocation.
        if (NativeSet.IsMethod(fnValue.FunctionName))
        {
            var nativeArgs = new TsValue[args.Length + 1];
            nativeArgs[0] = invocationReceiver ?? TsValue.Void;
            Array.Copy(args, 0, nativeArgs, 1, args.Length);
            return InvokeNativeSet(fnValue.FunctionName, nativeArgs, module, ctx, caller);
        }

        if (NativeMap.IsMethod(fnValue.FunctionName))
        {
            var nativeArgs = new TsValue[args.Length + 1];
            nativeArgs[0] = invocationReceiver ?? TsValue.Void;
            Array.Copy(args, 0, nativeArgs, 1, args.Length);
            return InvokeNativeMap(fnValue.FunctionName, nativeArgs, module, ctx, caller);
        }

        // Spread calls, `?.()` and the statics held as values arrive here; neither uses a receiver.
        if (fnValue.FunctionName is Uint8ArrayOfCall or Uint8ArrayFromCall)
            return ExecuteHigherOrderIntrinsic(fnValue.FunctionName, args, module, ctx, caller);

        if (!(fnValue.FunctionName == "BigInt" && module.FunctionIndex.ContainsKey("BigInt")) &&
            Builtins.TryGet(fnValue.FunctionName, out var builtin))
            return ordinaryDynamic && fnValue.FunctionName == "Number" && ctx.IsNumberReference(fnValue, module.NumberIdentity)
                ? InvokeNumberBuiltin(NumberSiteKind.CallNumber, args, module, ctx, caller)
                : InvokeSelectedBuiltin(fnValue.FunctionName, builtin, args, module, ctx, caller);

        if (module.FunctionIndex.TryGetValue(fnValue.FunctionName, out int fnIdx))
        {
            var calleeFunc = module.Functions[fnIdx];
            _profile.RecordCall(module.Name, calleeFunc.Name);
            // Ciclo 10 (W, W-10): un método llamado por valor no trae
            // receptor; el parámetro fantasma `this` del slot 0 recibe
            // `Void` (decisión del ciclo 9: `this` en un estático es `Void`).
            // Solo los miembros de clase ("C::m") tienen ese parámetro: las
            // funciones top-level nunca contienen "::" y las lambdas se llaman
            // "$lambda_...". Una función top-level SÍ puede declarar un
            // parámetro llamado `this`, por eso la mitad "::" del
            // discriminador es imprescindible.
            // Desviación del plan (§2.5): el fragmento del plan leía
            // `calleeFunc.Parameters[0].Name == "this"`, pero BytecodeFunction
            // no tiene lista `Parameters` (solo `ParameterCount`): no
            // compila. La corrección mínima es `ParameterCount > 0`:
            // GenerateMethodFunction/GenerateAccessorFunction ponen el
            // fantasma `this` en el slot 0 de forma incondicional
            // (IRGenerator.cs:503, :613), así que toda función "::" tiene
            // `this` en el slot 0 y ParameterCount >= 1; los ctores ya
            // quedaron fuera por el guarda de arriba.
            bool usesLegacyPhantom = calleeFunc.Name.Contains("::", StringComparison.Ordinal) && calleeFunc.ParameterCount > 0;
            // A newly scoped ordinary tag reference may bind a plain function,
            // not rebind a detached declared method picked by legacy dispatch.
            // The positive managed branch does not reach this helper.
            if (preserveDeclaredDetachment && usesLegacyPhantom) invocationReceiver = null;
            var callArgs = usesLegacyPhantom
                ? new[] { IsLiveStringBox(invocationReceiver ?? TsValue.Void, ctx) ? invocationReceiver! : TsValue.Void }.Concat(args).ToArray()
                : args;
            var newFrame = CreateCallFrame(calleeFunc, caller, callArgs, ctx, fnValue.Captured, invocationReceiver);
            if (calleeFunc.IsGenerator)
                return new TsGeneratorValue(module, newFrame);

            return ExecuteManagedFrame(calleeFunc, newFrame, module, ctx);
        }

        if (TryGetHostFunction(fnValue.FunctionName, out var host))
            return InvokeRegisteredHost(host, fnValue.FunctionName, args) ?? TsValue.Null;

        throw new InvalidOperationException($"Function '{fnValue.FunctionName}' not found");
    }

    private enum GeneratorResume { Next, Return, Throw }

    // The function names are for display only. Invocation and equality
    // distinguish these three held references from ordinary function values.
    private static readonly TsFunctionValue GeneratorNextReference = new("Generator.prototype.next");
    private static readonly TsFunctionValue GeneratorReturnReference = new("Generator.prototype.return");
    private static readonly TsFunctionValue GeneratorThrowReference = new("Generator.prototype.throw");

    private static bool TryGeneratorReference(TsValue value, out GeneratorResume method)
    {
        if (ReferenceEquals(value, GeneratorNextReference)) { method = GeneratorResume.Next; return true; }
        if (ReferenceEquals(value, GeneratorReturnReference)) { method = GeneratorResume.Return; return true; }
        if (ReferenceEquals(value, GeneratorThrowReference)) { method = GeneratorResume.Throw; return true; }
        method = default;
        return false;
    }

    private bool TryInvokeGeneratorMethod(string name, TsValue[] args, BytecodeModule module,
        ExecutionContext ctx, CallFrame caller, out TsValue result)
    {
        result = TsValue.Null;
        var receiver = args.Length > 0 ? args[0] : TsValue.Void;
        bool qualified = name is "Generator::next" or "Generator::return" or "Generator::throw";
        string selector = qualified ? name["Generator::".Length..] : name;
        if ((!qualified && receiver is not TsGeneratorValue) || selector is not ("next" or "return" or "throw"))
            return false;
        var method = selector switch { "return" => GeneratorResume.Return, "throw" => GeneratorResume.Throw, _ => GeneratorResume.Next };
        result = InvokeGeneratorMember(receiver, method, args.Length > 1 ? args[1] : TsValue.Void, module, ctx, caller);
        return true;
    }

    private TsValue InvokeGeneratorMember(TsValue? receiver, GeneratorResume method, TsValue value,
        BytecodeModule module, ExecutionContext ctx, CallFrame caller)
    {
        if (receiver is not TsGeneratorValue generator)
            throw NativeMap.TypeError($"Generator.prototype.{method.ToString().ToLowerInvariant()} requires a generator receiver");
        return ResumeGenerator(generator, module, ctx, caller, method, value);
    }

    private static bool IsStructuredGenerator(CallFrame frame) =>
        frame.Function.Instructions.Length > 0 && frame.Function.Instructions[0] == Opcodes.GStart;

    // Return true when control should continue in the frame. All non-Jump
    // terminal completions keep the original script value, including undefined.
    private static bool ContinueGeneratorCompletion(CallFrame frame, GeneratorCompletion completion, out TsValue result)
    {
        result = completion.Value;
        while (true)
        {
            if (completion.Kind == GeneratorCompletionKind.Jump && completion.Exits == 0)
            {
                frame.InstructionPointer = completion.Target;
                return true;
            }
            if (frame.GeneratorRegions is not { Count: > 0 } regions)
            {
                if (completion.Kind == GeneratorCompletionKind.Jump)
                    throw new InvalidOperationException("Invalid generator region exit");
                return false;
            }
            var region = regions.Peek();
            while (frame.StackPointer > region.Baseline)
                frame.Pop();
            if (completion.Kind == GeneratorCompletionKind.Throw &&
                region.Phase == GeneratorPhase.Try && region.CatchOffset >= 0)
            {
                region.Phase = GeneratorPhase.Catch;
                frame.Push(completion.Value);
                frame.InstructionPointer = region.CatchOffset;
                return true;
            }
            if (completion.Kind == GeneratorCompletionKind.Jump)
                completion = completion with { Exits = completion.Exits - 1 };
            if (region.Phase != GeneratorPhase.Finally && region.FinallyOffset >= 0)
            {
                region.Phase = GeneratorPhase.Finally;
                region.Pending = completion;
                frame.InstructionPointer = region.FinallyOffset;
                return true;
            }
            regions.Pop();
        }
    }

    private TsValue ResumeGenerator(TsGeneratorValue generator, BytecodeModule module, ExecutionContext ctx,
        CallFrame caller, GeneratorResume method, TsValue value)
    {
        if (generator.Frame?.Function.IsAsync == true)
            return ResumeUnchangedAsyncGenerator(generator, module, ctx, caller, method, value);
        if (generator.Running)
            throw NativeMap.TypeError("Generator is already running");

        if (generator.Done)
            return method == GeneratorResume.Throw
                ? throw new TsThrownException(value)
                : CreateIteratorResult(method == GeneratorResume.Return ? value : TsValue.Void, done: true);
        if (generator.Frame == null)
        {
            if (method == GeneratorResume.Next && generator.TryNextLegacy(out var legacyValue, out var legacyDone))
                return CreateIteratorResult(legacyValue, legacyDone);
            if (method == GeneratorResume.Next)
                throw new InvalidOperationException("Generator has no suspended frame");
            generator.Done = true;
            return method == GeneratorResume.Throw ? throw new TsThrownException(value) : CreateIteratorResult(value, done: true);
        }
        var frame = generator.Frame;
        var resumeModule = generator.Module ?? throw new InvalidOperationException("Generator has no defining module");

        var previousCaller = frame.Caller;
        var pushed = false;
        generator.Running = true;
        try
        {
            frame.Caller = caller;
            bool structured = IsStructuredGenerator(frame);
            bool dispatchesAbrupt = frame.InstructionPointer != 0 &&
                (structured ? frame.GeneratorRegions is { Count: > 0 } :
                    method == GeneratorResume.Throw && frame.TryHandlers is { Count: > 0 });
            if (method == GeneratorResume.Next || dispatchesAbrupt)
            {
                PushManagedFrame(ctx, frame);
                pushed = true;
            }
            if (method != GeneratorResume.Next)
            {
                bool resumed = false;
                if (pushed)
                {
                    if (structured)
                        resumed = ContinueGeneratorCompletion(frame, new(method == GeneratorResume.Throw
                            ? GeneratorCompletionKind.Throw : GeneratorCompletionKind.Return, value), out _);
                    else if (method == GeneratorResume.Throw)
                        resumed = InjectGeneratorThrow(generator, value);
                }
                if (!resumed)
                {
                    generator.Done = true;
                    return method == GeneratorResume.Throw ? throw new TsThrownException(value) : CreateIteratorResult(value, done: true);
                }
            }
            var returned = ExecuteFrame(frame, resumeModule, ctx);
            generator.Done = true;
            return CreateIteratorResult(FinishFunctionResult(frame.Function, returned), done: true);
        }
        catch (TsGeneratorYieldException yielded)
        {
            return CreateIteratorResult(yielded.Value, done: false);
        }
        catch (TsThrownException) when (MarkGeneratorDone(generator))
        {
            throw;
        }
        // RT-114: an interrupted frame is past its call with no result on the stack; it cannot be resumed.
        catch (Exception) when (pushed && MarkGeneratorDone(generator))
        {
            throw;
        }
        finally
        {
            try { if (pushed) PopManagedFrame(ctx, frame); }
            finally { frame.Caller = previousCaller; generator.Running = false; }
        }
    }

    private TsValue ResumeUnchangedAsyncGenerator(TsGeneratorValue generator, BytecodeModule module, ExecutionContext ctx,
        CallFrame caller, GeneratorResume method, TsValue abruptValue)
    {
        if (method == GeneratorResume.Return)
            return CompleteGenerator(generator, abruptValue);
        bool isThrow = method == GeneratorResume.Throw;
        if (generator.Done)
            return isThrow
                ? throw new TsThrownException(abruptValue ?? TsValue.Void)
                : CreateIteratorResult(TsValue.Void, done: true);
        if (generator.TryNextLegacy(out var legacyValue, out var legacyDone))
            return CreateIteratorResult(legacyValue, legacyDone);
        if (generator.Running)
            throw new InvalidOperationException("Generator is already running");
        if (generator.Frame == null || generator.Module == null)
            throw new InvalidOperationException("Generator has no suspended frame");

        var resumeModule = generator.Module;
        var frame = generator.Frame;
        frame.Caller = caller;

        // A refused push runs nothing, so the generator stays suspended where it was.
        var pushed = false;
        generator.Running = true;
        try
        {
            PushManagedFrame(ctx, frame);
            pushed = true;
            if (isThrow && !InjectGeneratorThrow(generator, abruptValue ?? TsValue.Void))
                throw new TsThrownException(abruptValue ?? TsValue.Void);
            var returned = ExecuteFrame(frame, resumeModule, ctx);
            generator.Done = true;
            return CreateIteratorResult(FinishFunctionResult(frame.Function, returned), done: true);
        }
        catch (TsGeneratorYieldException yielded)
        {
            return CreateIteratorResult(yielded.Value, done: false);
        }
        catch (Exception) when (pushed && MarkGeneratorDone(generator))
        {
            throw;
        }
        finally
        {
            try { if (pushed) PopManagedFrame(ctx, frame); }
            finally { generator.Running = false; }
        }
    }

    private static bool InjectGeneratorThrow(TsGeneratorValue generator, TsValue value)
    {
        var frame = generator.Frame;
        if (frame?.TryHandlers is not { Count: > 0 })
        {
            generator.Done = true;
            return false;
        }

        var handler = frame.TryHandlers.Pop();
        frame.StackPointer = handler.StackDepth;
        frame.Push(value);
        frame.InstructionPointer = handler.HandlerOffset;
        return true;
    }

    private static TsValue CompleteGenerator(TsGeneratorValue generator, TsValue value)
    {
        generator.Done = true;
        return CreateIteratorResult(value, done: true);
    }

    private static TsValue CreateIteratorResult(TsValue value, bool done)
    {
        var result = new TsObject("Object");
        result.SetField("value", value);
        result.SetField("done", new TsBoolValue(done));
        return new TsObjectValue(result);
    }

    private static string ResolveVirtualCalleeName(string calleeName, TsValue[] args)
    {
        if (calleeName.Contains("::", StringComparison.Ordinal) || args.Length == 0)
            return calleeName;

        return args[0] switch
        {
            TsObjectValue obj => $"{obj.Value.TypeName}::{calleeName}",
            TsArrayValue => $"Array::{calleeName}",
            TsMapValue => $"Map::{calleeName}",
            TsSetValue => $"Set::{calleeName}",
            TsUint8ArrayValue => $"Uint8Array::{calleeName}",
            TsRegexValue => $"RegExp::{calleeName}",
            TsGeneratorValue => $"Generator::{calleeName}",
            TsStringValue => TypeSharp.IR.StringValueOperand.WellFormedTarget(calleeName) ?? $"String::{calleeName}",
            _ => calleeName
        };
    }

    private static string DescribeReceiver(TsValue[] args)
    {
        if (args.Length == 0)
            return "<none>";

        return DescribeValue(args[0]);
    }

    private static string StringBoxPropertyKey(TsValue value) => value switch
    {
        TsFloat32Value { Value: 0 } or TsFloat64Value { Value: 0 } => "0",
        _ => ToPropertyKey(value),
    };

    internal static string ToPropertyKey(TsValue value) => value switch
    {
        TsStringValue text => text.Value,
        TsInt32Value number => number.Value.ToString(CultureInfo.InvariantCulture),
        TsInt64Value number => number.Value.ToString(CultureInfo.InvariantCulture),
        TsUInt64Value number => number.Value.ToString(CultureInfo.InvariantCulture),
        TsFloat32Value number => TypeSharp.Syntax.NumberFormatting.ToJsString(number.Value), // also maps -0 to "0"
        TsFloat64Value number => TypeSharp.Syntax.NumberFormatting.ToJsString(number.Value),
        TsBoolValue boolean => boolean.Value ? "true" : "false",
        TsNull => "null",
        TsVoid => "undefined",
        _ => value.ToString() ?? string.Empty
    };

    private static string DescribeValue(TsValue value)
    {
        return value switch
        {
            TsObjectValue obj => $"object:{obj.Value.TypeName}",
            TsArrayValue => "Array",
            TsMapValue => "Map",
            TsSetValue => "Set",
            TsUint8ArrayValue => "Uint8Array",
            TsFunctionValue fn => $"function:{fn.FunctionName}",
            TsRegexValue => "RegExp",
            TsGeneratorValue => "Generator",
            TsStringValue => "string",
            TsBoolValue => "boolean",
            TsInt32Value => "number:int32",
            TsInt64Value => "bigint:int64",
            TsUInt64Value => "bigint:uint64",
            TsBigIntValue => "bigint",
            TsNull => "null",
            TsVoid => "void",
            _ => value.GetType().Name
        };
    }

    private static TsRegexValue CreateRegex(string pattern, string flags)
    {
        const int maxPatternLength = 1024;
        const int maxFlagLength = 8;
        if (pattern.Length > maxPatternLength)
            throw new InvalidOperationException("Regular expression pattern exceeds the runtime limit");
        if (flags.Length > maxFlagLength)
            throw new InvalidOperationException("Regular expression flags exceed the runtime limit");

        var seen = new HashSet<char>();
        foreach (var flag in flags)
        {
            if (flag is not ('g' or 'i' or 'm' or 's' or 'u' or 'y'))
                throw new InvalidOperationException($"Unsupported regular expression flag '{flag}'");
            if (!seen.Add(flag))
                throw new InvalidOperationException($"Duplicate regular expression flag '{flag}'");
        }

        try
        {
            return new TsRegexValue(pattern, flags);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidOperationException($"Invalid regular expression literal: {ex.Message}", ex);
        }
    }

    // RT-61: spread, array rest and Array.from consume everything, so a generator is drained through its protocol
    // (same per-step accounting as the Set constructor, so an infinite generator stops at the execution limits).
    // Everything else is materialised by the static helper, which throws a script TypeError for non-iterables.
    private TsArray MaterializeIterable(TsValue source, BytecodeModule module, ExecutionContext ctx, CallFrame caller,
        bool ordinary)
    {
        if (source is not TsGeneratorValue generator)
            return MaterializeIterableValues(source, ctx, ordinary, debit: true);
        if (generator.Frame?.Function.IsAsync == true)
            throw NotIterableError(source);
        var result = ordinary ? ctx.Heap.AllocateArray(0) : ctx.Heap.AllocateNativeArray(0);
        while (true)
        {
            ctx.IncrementInstruction();
            ctx.CheckRecursionDepth();
            ctx.CheckMemory();
            ctx.CheckCancellation();
            var step = (TsObjectValue)ResumeGenerator(generator, module, ctx, caller, GeneratorResume.Next, TsValue.Void);
            if (step.Value.GetField("done") is TsBoolValue { Value: true })
                return result;
            result.Add(step.Value.GetField("value"));
        }
    }

    // `[...source]`: the elements go straight into the array under construction. Its count is taken
    // first, so appending an array to itself ends.
    private void AppendSpread(TsArray target, TsValue source, BytecodeModule module, ExecutionContext ctx,
        CallFrame caller)
    {
        if (source is TsGeneratorValue)
        {
            // A generator runs script, which must not see a half-built array: drain it first.
            var drained = MaterializeIterable(source, module, ctx, caller, ordinary: false);
            if (target.TryTakeOver(drained))
                return;
            source = new TsArrayValue(drained);
        }

        int count = IterableCount(source, ctx);
        ctx.Debit(count);
        long elements = IterableElementBytes(source, count);
        if (elements != 0) ctx.Charge(elements);
        target.ReserveAppend(count);
        AppendIterableValues(target, source, count, ctx, prepaid: true);
    }

    // for...of copies its source before the first iteration. An array-like object states its own length,
    // so its copy is charged like any other. The copy of a collection the script holds only has to fit:
    // a loop that leaves early would otherwise spend the whole quota and instruction budget on copies
    // that are garbage at once.
    private static TsArray MaterializeForOf(TsValue source, ExecutionContext ctx)
    {
        if (source is TsObjectValue { Value.NativeUrlSearchParams: null })
            return MaterializeIterableValues(source, ctx, ordinary: false, debit: true);
        int count = IterableCount(source, ctx);
        ctx.EnsureAllocatable(checked(64 + 8L * count + IterableElementBytes(source, count)));
        var copy = new TsArray(count);
        AppendIterableValues(copy, source, count, ctx, prepaid: false);
        return copy;
    }

    private static TsArray MaterializeIterableValues(TsValue source, ExecutionContext ctx, bool ordinary, bool debit)
    {
        int count = IterableCount(source, ctx);
        if (debit) ctx.Debit(count);
        long elements = IterableElementBytes(source, count);
        ctx.EnsureAllocatable(checked(64 + 8L * count + elements));
        if (elements != 0) ctx.Charge(elements);
        var result = ordinary ? ctx.Heap.AllocateArray(count) : ctx.Heap.AllocateNativeArray(count);
        AppendIterableValues(result, source, count, ctx, prepaid: true);
        return result;
    }

    private static int IterableCount(TsValue source, ExecutionContext ctx)
    {
        switch (source)
        {
            case TsArrayValue array:
                return array.Value.Count;
            case TsStringValue text:
            {
                int count = 0;
                for (int i = 0; i < text.Value.Length; i += CodePointUnits(text.Value, i))
                    CheckpointCancellation(ctx, count++);
                return count;
            }
            case TsUint8ArrayValue bytes:
                return bytes.Length;
            case TsSetValue set:
                return set.Value.Count;
            case TsMapValue map:
                return map.Value.Count;
            case TsObjectValue { Value.NativeUrlSearchParams: { } uspState }:
                return uspState.Pairs.Count;
            case TsObjectValue obj when obj.Value.GetField("length") is var length and not (TsNull or TsVoid):
                return ArrayFromLength(length, "Array-like");
            default:
                throw NotIterableError(source);
        }
    }

    // What the elements allocate beyond their slots: a string for each character, an array for each entry.
    private static long IterableElementBytes(TsValue source, int count) => source switch
    {
        TsStringValue text => 24L * count + 2L * text.Value.Length,
        TsMapValue => EntryPairBytes * count,
        TsObjectValue { Value.NativeUrlSearchParams: not null } => EntryPairBytes * count,
        _ => 0
    };

    private const long EntryPairBytes = 64 + 2 * 8;

    private static int CodePointUnits(string text, int index) =>
        char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]) ? 2 : 1;

    private static void CheckpointCancellation(ExecutionContext ctx, int index)
    {
        if ((index & 255) == 0) ctx.CheckCancellation();
    }

    // Appends the first `count` values of a source that IterableCount accepted. The caller has made room
    // for the slots and for IterableElementBytes, and says whether it paid for them.
    private static void AppendIterableValues(TsArray target, TsValue source, int count, ExecutionContext ctx,
        bool prepaid)
    {
        TsValue Pair(TsValue key, TsValue value)
        {
            var pair = prepaid ? ctx.Heap.CreatePrepaidArray(2) : new TsArray(2);
            pair.Add(key);
            pair.Add(value);
            return new TsArrayValue(pair);
        }

        for (int i = 0, unit = 0; i < count; i++)
        {
            CheckpointCancellation(ctx, i);
            switch (source)
            {
                case TsArrayValue array:
                    target.Add(array.Value.Get(i));
                    break;
                case TsStringValue text:
                {
                    int units = CodePointUnits(text.Value, unit);
                    target.Add(TsValue.FromString(text.Value.Substring(unit, units)));
                    unit += units;
                    break;
                }
                case TsUint8ArrayValue bytes:
                    target.Add(TsValue.FromInt32(bytes.Get(i)));
                    break;
                case TsSetValue set:
                    target.Add(set.Value.GetAt(i));
                    break;
                case TsMapValue map:
                {
                    var entry = map.Value.GetEntryAt(i);
                    target.Add(Pair(entry.Key, entry.Value));
                    break;
                }
                case TsObjectValue { Value.NativeUrlSearchParams: { } uspState }:
                {
                    var entry = uspState.Pairs[i];
                    target.Add(Pair(TsValue.FromString(entry.Key), TsValue.FromString(entry.Value)));
                    break;
                }
                case TsObjectValue obj:
                    target.Add(obj.Value.GetField(i.ToString(CultureInfo.InvariantCulture)));
                    break;
            }
        }
    }

    private static TsValue[] ToArgumentArray(TsValue argumentArray, ExecutionContext ctx)
    {
        if (argumentArray is not TsArrayValue arrayValue)
            throw new InvalidOperationException("Spread call requires an argument array");

        ctx.EnsureAllocatable(8L * arrayValue.Value.Count); // a second copy, gone once the callee takes it
        var args = new TsValue[arrayValue.Value.Count];
        for (int i = 0; i < args.Length; i++)
            args[i] = arrayValue.Value.Get(i);
        return args;
    }

    private static bool TryGetVirtualFieldCallable(
        string calleeName,
        TsValue[] args,
        out TsValue callable)
    {
        callable = TsValue.Null;
        if (calleeName.Contains("::", StringComparison.Ordinal) || args.Length == 0)
            return false;

        var field = args[0] is TsObjectValue obj
            ? obj.Value.GetField(calleeName)
            : NativeBigInt.Read(args[0], calleeName) ?? NativeString.ReadFactory(args[0], calleeName);
        if (field is not TsFunctionValue)
            return false;

        callable = field;
        return true;
    }

    private static TsValue FinishFunctionResult(BytecodeFunction function, TsValue? result)
    {
        var value = result ?? TsValue.Void;
        if (!function.IsAsync)
            return value;
        return value is TsPromiseValue promise
            ? promise
            : TsPromiseValue.Resolved(value);
    }

    private static TsValue AwaitValue(TsValue value, ExecutionContext ctx)
    {
        return value is TsPromiseValue promise
            ? promise.Await(ctx.CancellationToken)
            : value;
    }

    private bool TryResolveCachedCallee(BytecodeFunction caller, int instructionOffset, string calleeName,
        BytecodeModule module, out int calleeIndex)
    {
        var cache = _callInlineCaches.GetValue(caller, static _ => new ConcurrentDictionary<int, int>());
        if (cache.TryGetValue(instructionOffset, out calleeIndex))
            return true;
        if (!module.FunctionIndex.TryGetValue(calleeName, out calleeIndex) &&
            !TryResolveSuperCallee(calleeName, module, out calleeIndex) &&
            !TryResolveSpreadSuperCallee(calleeName, module, out calleeIndex) &&
            !TryResolveInheritedConstructor(calleeName, module, out calleeIndex))
            return false;
        cache.TryAdd(instructionOffset, calleeIndex);
        return true;
    }

    // RT-97: the function of a `super.m(...)` operand, which depends on the image alone.
    private static bool TryResolveSuperCallee(string operand, BytecodeModule module, out int calleeIndex)
    {
        calleeIndex = -1;
        if (!MethodOperand.TryParseSuper(operand, out char find, out _, out var type, out var member))
            return false;
        calleeIndex = module.Methods.ResolveSuper(find, type, member);
        return calleeIndex >= 0;
    }

    // RT-97: only `super()` calls a "Class::.ctor" by name. When Class declares none, the call is the
    // one of its nearest ancestor with a constructor, and nothing when the whole chain has none.
    private static bool TryResolveInheritedConstructor(string operand, BytecodeModule module, out int calleeIndex)
    {
        calleeIndex = ResolveMissingConstructor(operand, module);
        return calleeIndex >= 0;
    }

    private static bool IsSuperOfClassesWithoutConstructor(string operand, BytecodeModule module) =>
        ResolveMissingConstructor(operand, module) == ClassMethods.NoConstructor;

    private static int ResolveMissingConstructor(string operand, BytecodeModule module) =>
        operand.EndsWith(ClassMethods.ConstructorSuffix, StringComparison.Ordinal)
            ? module.Methods.ResolveConstructor(operand[..^ClassMethods.ConstructorSuffix.Length])
            : ClassMethods.UnknownConstructor;

    // RT-97: `super(...xs)` runs the function `super()` would run.
    private static bool TryResolveSpreadSuperCallee(string operand, BytecodeModule module, out int calleeIndex)
    {
        calleeIndex = -1;
        return MethodOperand.TryParseSpreadSuper(operand, out var target) &&
            (module.FunctionIndex.TryGetValue(target, out calleeIndex) ||
             TryResolveInheritedConstructor(target, module, out calleeIndex));
    }

    // A spread `super(...)` no script constructor answers: that of the builtin Error, or nothing.
    private static TsValue InvokeSpreadSuperWithoutFunction(string operand, TsValue[] args, BytecodeModule module,
        ExecutionContext ctx)
    {
        MethodOperand.TryParseSpreadSuper(operand, out var target);
        if (target == ErrorMembers.InitName)
            return ErrorMembers.InitBuiltin(SpreadSuperArguments(operand, args, ctx));
        if (IsSuperOfClassesWithoutConstructor(target, module))
            return TsValue.Void;
        throw new InvalidOperationException($"Function '{target}' not found");
    }

    // A spread `super` call passes the receiver and one array with the rest of the arguments.
    private static TsValue[] SpreadSuperArguments(string operand, TsValue[] args, ExecutionContext ctx) =>
        MethodOperand.IsSpreadSuper(operand) ||
        MethodOperand.TryParseSuper(operand, out _, out bool spread, out _, out _) && spread
            ? [args[0], .. ToArgumentArray(args[1], ctx)]
            : args;

    // RT-97: the function a typed call of the function `declared` runs: the override of the receiver's
    // class, if it has one. A `super` call names its function whatever the receiver.
    private static int SelectOverride(int declared, string operand, TsValue[] args, BytecodeModule module) =>
        module.Methods.Overridden![declared] is { } method && operand[0] != '\u0001' &&
        args is [TsObjectValue { Value.IsScriptInstance: true } receiver, ..]
            ? module.Methods.Select(method, declared, receiver.Value.TypeName) : declared;

    // RT-97: the CALL of a method without a body. Returns the frame it pushed, or null when the value
    // of the call is already on the caller's stack.
    private CallFrame? EnterBodylessCall(string operand, int argCount, BytecodeModule module, ExecutionContext ctx,
        CallFrame caller)
    {
        if (!MethodOperand.TryParseVirtual(operand, out var member) || argCount < 1)
            throw new InvalidOperationException($"Function '{operand}' not found");
        var args = new TsValue[argCount];
        for (int i = argCount - 1; i >= 0; i--)
            args[i] = caller.Pop();
        if (!TryResolveBodylessCall(member, args, module, ctx, caller, out int target, out var answer, out var own))
        {
            if (own != null)
                return EnterOwnMember(own, member, args, module, ctx, caller);
            caller.Push(answer);
            return null;
        }
        var function = module.Functions[target];
        _profile.RecordCall(module.Name, function.Name);
        var frame = CreateCallFrame(function, caller, args, ctx);
        if (function.IsGenerator)
        {
            caller.Push(new TsGeneratorValue(module, frame));
            return null;
        }
        PushInlineFrame(ctx, frame);
        return frame;
    }

    // RT-97: a typed tag holds the declared method itself instead of a call by name.
    private static bool TryOverriddenMethod(BytecodeFunction body, TsValue receiver, BytecodeModule module, out int target)
    {
        target = -1;
        if (module.Methods.Overridden is not { } overridden ||
            receiver is not TsObjectValue { Value.IsScriptInstance: true } obj ||
            !module.FunctionIndex.TryGetValue(body.Name, out int ordinal) || overridden[ordinal] is not { } declared)
            return false;
        target = module.Methods.Select(declared, ordinal, obj.Value.TypeName);
        return target != ordinal;
    }

    // A typed method call answered by the own member `own` of the receiver, `args[0]`. An arrow or
    // function expression and a method value run as a frame of their own, like the method they stand
    // for; any other function is called as a value. Returns the frame it pushed, or null when the value
    // of the call is already on the caller's stack.
    private CallFrame? EnterOwnMember(TsValue own, string member, TsValue[] args, BytecodeModule module,
        ExecutionContext ctx, CallFrame caller)
    {
        if (own is not TsFunctionValue callable)
            throw Builtins.ArrayScriptError("TypeError", $"{member} is not a function");
        var name = callable.FunctionName;
        if (name.EndsWith(ClassMethods.ConstructorSuffix, StringComparison.Ordinal))
            throw Builtins.ArrayScriptError("TypeError",
                $"Class constructor {name[..^ClassMethods.ConstructorSuffix.Length]} cannot be invoked without 'new'");
        // The linker prefixes the names of arrows.
        if ((callable.IsMethodValue || name.Contains("$lambda_", StringComparison.Ordinal) &&
                !name.Contains("::", StringComparison.Ordinal)) &&
            module.FunctionIndex.TryGetValue(name, out int ordinal))
        {
            var function = module.Functions[ordinal];
            _profile.RecordCall(module.Name, function.Name);
            var frame = callable.IsMethodValue
                ? CreateCallFrame(function, caller, args, ctx, null, args[0])
                : CreateCallFrame(function, caller, args[1..], ctx, callable.Captured);
            if (function.IsGenerator)
            {
                caller.Push(new TsGeneratorValue(module, frame));
                return null;
            }
            PushInlineFrame(ctx, frame);
            return frame;
        }
        var receiver = NativeDate.GetIntrinsicMethod(callable) is not null
            || NativeMap.IsIntrinsicReference(callable) ? args[0] : null;
        caller.Push(TryInvokeStringCallable(callable, args.AsSpan(1), module, ctx, caller, out var text)
            ? text : InvokeCallable(callable, args[1..], module, ctx, caller, receiver));
        return null;
    }

    // RT-97: a typed call of an abstract or body-less optional method. True with the function of the
    // receiver's class or of its nearest ancestor to run on `args`; false with the own member of a
    // receiver that holds one, or with the answer of its accessor. No function of an unrelated class
    // ever runs.
    private bool TryResolveBodylessCall(string member, TsValue[] args, BytecodeModule module, ExecutionContext ctx,
        CallFrame caller, out int target, out TsValue answer, out TsValue? held)
    {
        target = -1;
        answer = TsValue.Void;
        held = null;
        if (args[0] is TsNull or TsVoid)
            throw NullishCallError(args[0], member);
        if (args[0] is TsObjectValue { Value: var receiver })
        {
            if (TryClassAccessor(args[0], member, module, out var accessor))
            {
                answer = CallAccessorResult(accessor, member, args, module, ctx, caller);
                return false;
            }
            if (receiver.Fields.TryGetValue(member, out var own))
            {
                held = own;
                return false;
            }
            if (receiver.IsScriptInstance && receiver.TypeName != "Object")
            {
                target = module.Methods.ResolveSuper(MethodOperand.SuperWalk, receiver.TypeName, member);
                if (target >= 0)
                    return true;
            }
            if (member == "toString" && args.Length == 1 && ErrorMembers.IsErrorObject(receiver))
            {
                answer = TsValue.FromString(ErrorMembers.Display(receiver));
                return false;
            }
        }
        throw Builtins.ArrayScriptError("TypeError", $"{member} is not a function");
    }

    // A `super` call no function answers: Error.prototype.toString, or nothing.
    private static TsValue InvokeSuperWithoutFunction(string operand, TsValue[] args, BytecodeModule module)
    {
        MethodOperand.TryParseSuper(operand, out char find, out _, out var type, out var member);
        if (module.Methods.ResolveSuper(find, type, member) == ClassMethods.SuperIsErrorText &&
            args is [TsObjectValue self, ..])
            return TsValue.FromString(ErrorMembers.Display(self.Value));
        throw Builtins.ArrayScriptError("TypeError", $"super.{member} is not a function");
    }

    // RT-97: the method of a member call depends on the receiver, so the site cache answers only while
    // it names the receiver's method. A class instance answers with its own or its nearest inherited
    // method; when the image cannot vouch for the whole chain and finds none there, the instance runs
    // the function of its class name, else the first function the site resolved.
    private bool TryResolveMemberCallee(BytecodeFunction caller, int instructionOffset, string selector,
        string resolvedName, TsValue[] args, BytecodeModule module, out int calleeIndex)
    {
        var cache = _callInlineCaches.GetValue(caller, static _ => new ConcurrentDictionary<int, int>());
        bool seen = cache.TryGetValue(instructionOffset, out int first);
        if (seen && string.Equals(module.Functions[first].Name, resolvedName, StringComparison.Ordinal))
        {
            calleeIndex = first;
            return true;
        }
        bool instance = !ReferenceEquals(resolvedName, selector) && IsClassInstanceReceiver(args);
        if (instance)
        {
            var receiver = ((TsObjectValue)args[0]).Value;
            var members = module.Methods.For(receiver.TypeName);
            if (members.Methods.TryGetValue(selector, out calleeIndex))
            {
                // An own field that is not a function hides an inherited method.
                if (receiver.Fields.ContainsKey(selector) && module.Functions[calleeIndex].Name != resolvedName)
                    return false;
                // Kept for the receivers of this site whose chain the image cannot follow.
                if (!seen)
                    cache.TryAdd(instructionOffset, calleeIndex);
                return true;
            }
            if (members.Complete)
                return false;
        }
        if (module.FunctionIndex.TryGetValue(resolvedName, out calleeIndex))
        {
            if (instance)
            {
                var found = module.Functions[calleeIndex];
                // A static method named after the receiver's class does not replace an inherited
                // method. With nothing resolved before, it still runs, and the site does not keep it.
                // Under a shared class name the function may be another class's: the site's first
                // resolution wins too.
                if (found.IsMarkedStaticMethod || seen && found.IsMarkedSharedNameMethod)
                {
                    if (seen)
                        calleeIndex = first;
                    return true;
                }
            }
            if (!seen)
                cache.TryAdd(instructionOffset, calleeIndex);
            return true;
        }
        calleeIndex = first;
        return seen && IsClassInstanceReceiver(args);
    }

    // Literals, JSON and host objects are "Object"; the other names below belong to builtins.
    private static bool IsClassInstanceReceiver(TsValue[] args) =>
        args.Length > 0 && args[0] is TsObjectValue { Value: { NativeDateTimestamp: null, NativeStringBacking: null } obj } &&
        obj.TypeName is not ("Object" or "Date" or NativeUrlSearchParams.TypeName) &&
        !ErrorMembers.IsBuiltinName(obj.TypeName);

    private static TsValue? InvokeRegisteredHost(HostFunctionDelegate function, string name, TsValue[] args)
    {
        ExecutionContext.Running?.CheckCancellation(); // a native may call the host with no instruction between
        try
        {
            return function(name, args);
        }
        catch (TsRecoverableHostException)
        {
            throw Builtins.ArrayScriptError("Error", "Host function failed");
        }
    }

    private bool TryGetHostFunction(string name, out HostFunctionDelegate function)
    {
        if (_hostFunctions.TryGetValue(name, out function!))
            return true;

        var matches = _hostFunctions
            .Where(pair => pair.Key.EndsWith($".{name}", StringComparison.Ordinal))
            .Select(pair => pair.Value)
            .Take(2)
            .ToArray();
        if (matches.Length == 1)
        {
            function = matches[0];
            return true;
        }

        function = null!;
        return false;
    }

    private static int ReadInt32(byte[] bytecode, ref int ip)
    {
        int value = BitConverter.ToInt32(bytecode, ip);
        ip += 4;
        return value;
    }

    private static long ReadInt64(byte[] bytecode, ref int ip)
    {
        long value = BitConverter.ToInt64(bytecode, ip);
        ip += 8;
        return value;
    }

    private static ulong ReadUInt64(byte[] bytecode, ref int ip)
    {
        ulong value = BitConverter.ToUInt64(bytecode, ip);
        ip += 8;
        return value;
    }

    private static float ReadFloat(byte[] bytecode, ref int ip)
    {
        float value = BitConverter.ToSingle(bytecode, ip);
        ip += 4;
        return value;
    }

    private static double ReadDouble(byte[] bytecode, ref int ip)
    {
        double value = BitConverter.ToDouble(bytecode, ip);
        ip += 8;
        return value;
    }

    private static decimal ReadDecimal(byte[] bytecode, ref int ip)
    {
        int lo = BitConverter.ToInt32(bytecode, ip);
        int mid = BitConverter.ToInt32(bytecode, ip + 4);
        int hi = BitConverter.ToInt32(bytecode, ip + 8);
        int flags = BitConverter.ToInt32(bytecode, ip + 12);
        ip += 16;
        return new decimal(new[] { lo, mid, hi, flags });
    }
}
