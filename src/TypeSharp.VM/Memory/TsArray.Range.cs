using RangeContext = TypeSharp.VM.Interpreter.ExecutionContext;

namespace TypeSharp.VM.Memory;

public sealed partial class TsArray
{
    private const int RangeChunk = 256;
    private const long ElementBytes = 8;
    // Existing heap object model (64) plus two owner/epoch pairs (32).
    private const long RangeArrayOverhead = 96;

    private readonly record struct BufferCharge(TsHeap? Owner, long Epoch)
    {
        internal BufferCharge(TsHeap owner) : this(owner, owner.ArrayChargeEpoch) { }
        // Template storage is in the same heap's permanent ledger, not in its resettable one.
        internal static BufferCharge Permanent(TsHeap owner) => new(owner, long.MinValue);
        internal bool IsCurrent(TsHeap heap) =>
            ReferenceEquals(heap, Owner) && (Epoch == long.MinValue || Epoch == heap.ArrayChargeEpoch);
    }

    private BufferCharge _elementCharge;
    private BufferCharge _presenceCharge;
    // Allocation provenance must survive legacy growth clearing BufferCharge.
    // Subsequent initialization or range mutation must never mint it.
    private readonly BufferCharge _ordinaryAllocation;
    // The ledger that pays for growth: the allocating heap, or the one whose script last mutated the array.
    private TsHeap? _growthHeap;

    internal TsArray(int capacity, TsHeap owner) : this(capacity)
    {
        _ordinaryAllocation = _elementCharge = new BufferCharge(owner);
        _growthHeap = owner;
    }

    // An array that a script is about to mutate is charged to that script's ledger from now on, whoever
    // created it. This grants no ordinary provenance.
    internal void ChargeGrowthTo(TsHeap heap) => _growthHeap = heap;

    private TsArray(TsHeap owner, int capacity) : this(capacity)
    {
        _elementCharge = new BufferCharge(owner);
        _growthHeap = owner;
    }

    // An array a native builds for script: its ledger owns it, without ordinary-array provenance. The
    // caller charges the 64 + 8 * capacity bytes.
    internal static TsArray CreateNative(TsHeap owner, int capacity) => new(owner, capacity);

    // Pays for all of a known number of appends before any of them. A spread sizes the buffer for what
    // it appends, and `[...a, x]` adds a little after it: the next growth takes an eighth, not the double.
    internal void ReserveAppend(int extra)
    {
        int before = _elements.Length;
        EnsureCapacity((long)_count + extra);
        if (_elements.Length != before) _sizedBySpread = true;
    }

    private bool _sizedBySpread;

    // An empty array without buffers can take over the ones a drained source has already paid for.
    internal bool TryTakeOver(TsArray drained)
    {
        if (_count != 0 || _elements.Length != 0 || _presence != null) return false;
        CheckTemplateWrite();
        (_elements, _presence, _count) = (drained._elements, drained._presence, drained._count);
        (_elementCharge, _presenceCharge) = (drained._elementCharge, drained._presenceCharge);
        return true;
    }

    private TsArray(TsValue[] elements, bool[]? presence, int count, TsHeap owner, bool ordinaryAllocation = true)
    {
        _elements = elements;
        _presence = presence;
        _count = count;
        _growthHeap = owner;
        _elementCharge = new BufferCharge(owner);
        if (ordinaryAllocation) _ordinaryAllocation = _elementCharge;
        if (presence != null) _presenceCharge = new BufferCharge(owner);
    }

    internal bool IsLiveOrdinaryArray(TsHeap heap) =>
        !IsTemplateFrozen && _ordinaryAllocation.IsCurrent(heap);

    internal static TsArrayValue CreateOwnedObjectKeys(TsValue[] elements, TsHeap heap, long bytes)
    {
        var result = new TsArrayValue(new TsArray(elements, null, elements.Length, heap));
        heap.AccountRangeArray(bytes);
        return result;
    }

    internal static TsArrayValue CreateOwnedRegexMatch(TsValue[] elements, TsHeap heap,
        TsValue index, TsStringValue input) =>
        new(new TsArray(elements, null, elements.Length, heap, ordinaryAllocation: false), index, input);

    internal static int CheckRangeLength(long length)
    {
        if (length < 0 || length > Array.MaxLength)
            throw new InvalidOperationException("Array length exceeds the supported range");
        return (int)length;
    }

    private static void Debit(RangeContext context, long work)
    {
        context.CheckCancellation();
        long used = context.InstructionCount;
        long limit = context.Limits.MaximumInstructions;
        if (used < 0 || used > limit || work > limit - used)
            throw new InvalidOperationException("Execution limit exceeded");
        context.InstructionCount = checked(used + work);
    }

    private static void Reserve(RangeContext context, long extras)
    {
        context.CheckCancellation();
        if (!Fits(context, extras))
            throw new InvalidOperationException("Memory limit exceeded while processing Array range");
    }

    private static bool Fits(RangeContext context, long extras)
    {
        long used = context.Heap.LogicalBytes;
        long limit = Math.Min(context.Heap.MaxBytes, context.Limits.MaximumMemoryBytes);
        long pending = checked(context.PendingNativeStringBytes + context.PendingBigIntBytes + context.PendingUint8ArrayBytes);
        return used >= 0 && used <= limit && pending <= limit - used && extras <= limit - used - pending;
    }

    private long UntrackedStorage(TsHeap heap) => checked(
        (_elementCharge.IsCurrent(heap) ? 0 : ElementBytes * _elements.Length) +
        (_presenceCharge.IsCurrent(heap) ? 0 : _presence?.LongLength ?? 0));

    internal TsArrayValue CopyArrayRange(int start, int count, RangeContext context)
    {
        // The copy and element buffer zeroing are both known before allocation.
        Debit(context, checked(2L * count));
        long untracked = UntrackedStorage(context.Heap);
        long elementStorage = checked(ElementBytes * count);
        long peak = checked(untracked + elementStorage + RangeArrayOverhead);
        Reserve(context, peak);
        TsValue[] elements = count == 0 ? Array.Empty<TsValue>() : new TsValue[count];
        context.CheckCancellation();
        bool[]? presence = null;
        for (int i = 0; i < count; i++)
        {
            if ((i % RangeChunk) == 0) context.CheckCancellation();
            if (IsHole(start + i))
            {
                if (presence == null)
                {
                    // Only the first hole needs a bitmap. Earlier copied slots were dense.
                    Debit(context, checked((long)count + i));
                    peak = checked(peak + count);
                    Reserve(context, peak);
                    presence = new bool[count];
                    context.CheckCancellation();
                    FillPrefix(presence, i, context);
                }
            }
            else
            {
                elements[i] = _elements[start + i];
                if (presence != null) presence[i] = true;
            }
        }

        Reserve(context, peak);
        var array = new TsArray(elements, presence, count, context.Heap);
        Reserve(context, peak);
        var result = new TsArrayValue(array);
        context.CheckCancellation();
        context.Heap.AccountRangeArray(checked(RangeArrayOverhead + elementStorage + (presence?.LongLength ?? 0)));
        return result;
    }

    internal void MoveArrayRangeSlot(int source, int destination, RangeContext context)
    {
        Debit(context, 1); // Observing this live source slot is work too.
        if (IsHole(source)) DeleteArrayRangeSlot(destination, context);
        else SetArrayRangeSlot(destination, _elements[source], context);
    }

    internal void SetArrayRangeSlot(int index, TsValue value, RangeContext context) =>
        WriteRange(RangeWrite.Set, index, value, context);

    internal void DeleteArrayRangeSlot(int index, RangeContext context) =>
        WriteRange(RangeWrite.Delete, index, TsValue.Void, context);

    internal void AssignArrayRangeLength(int length, RangeContext context) =>
        WriteRange(RangeWrite.Length, length, TsValue.Void, context);

    private enum RangeWrite { Set, Delete, Length }

    private void WriteRange(RangeWrite kind, int index, TsValue value, RangeContext context)
    {
        context.CheckCancellation();
        CheckTemplateWrite(); // Includes no-op deletes and final length assignment.
        int oldCount = _count;
        if (kind == RangeWrite.Delete && index >= oldCount)
        {
            Debit(context, 1);
            return;
        }

        int newCount = kind switch
        {
            RangeWrite.Set => Math.Max(oldCount, CheckRangeLength(checked((long)index + 1))),
            RangeWrite.Length => index,
            _ => oldCount
        };
        int capacity = _elements.Length;
        bool grow = newCount > capacity;
        int gapEnd = kind == RangeWrite.Set ? Math.Max(index, oldCount) : Math.Max(oldCount, newCount);
        int gap = gapEnd - oldCount;
        bool sparse = _presence != null || kind == RangeWrite.Delete || gap != 0;
        bool replacePresence = sparse && (_presence == null || grow);

        var heap = context.Heap;
        // What the buffers being replaced have already paid into this ledger.
        long heldElements = grow && _elementCharge.IsCurrent(heap) ? ElementBytes * _elements.Length : 0;
        long heldPresence = replacePresence && _presenceCharge.IsCurrent(heap) ? _presence?.LongLength ?? 0 : 0;
        if (grow)
        {
            // As in PlanCapacity: double, or an eighth more when the quota cannot take the double.
            long preferred = Math.Min(Array.MaxLength, Math.Max(checked(2L * capacity), newCount));
            long reduced = Math.Min(Array.MaxLength, Math.Max(capacity + Math.Max(1L, capacity / 8), newCount));
            long bytes = checked(UntrackedStorage(heap) + (ElementBytes + (replacePresence ? 1 : 0)) * preferred -
                heldElements - heldPresence);
            capacity = CheckRangeLength(preferred > reduced && !Fits(context, bytes) ? reduced : preferred);
        }
        int trim = Math.Max(oldCount - newCount, 0);

        // Reserve precisely the visible slot change and any actual buffer/pass work.
        // New CLR buffers are already zeroed; never separately clear a fresh gap.
        long work = checked((kind == RangeWrite.Length ? 0L : 1L)
            + (grow ? (long)capacity + oldCount : gap)
            + (replacePresence ? (long)capacity + oldCount : sparse ? gap : 0)
            + (long)trim * (sparse ? 2 : 1));
        Debit(context, work);

        long untracked = UntrackedStorage(heap);
        long newElementBytes = grow ? checked(ElementBytes * capacity) : 0;
        long newPresenceBytes = replacePresence ? capacity : 0;
        TsValue[] elements = _elements;
        bool[]? presence = _presence;
        long delta = 0;
        if (grow)
        {
            Reserve(context, checked(untracked + newElementBytes - heldElements));
            elements = new TsValue[capacity];
            context.CheckCancellation();
            CopyInChunks(_elements, elements, oldCount, context);
            delta = checked(newElementBytes - heldElements);
        }
        if (replacePresence)
        {
            Reserve(context, checked(untracked + newElementBytes + newPresenceBytes - heldElements - heldPresence));
            presence = new bool[capacity];
            context.CheckCancellation();
            if (_presence != null) CopyInChunks(_presence, presence, oldCount, context);
            else FillPrefix(presence, oldCount, context);
            delta = checked(delta + newPresenceBytes - heldPresence);
        }

        // No live slots change during cancellation-sensitive preparation. Some legacy
        // paths retain dead entries above Count; clear that range before extending.
        if (!grow)
        {
            for (int i = oldCount; i < gapEnd;)
            {
                context.CheckCancellation();
                int n = Math.Min(RangeChunk, gapEnd - i);
                Array.Clear(elements, i, n);
                if (presence != null && !replacePresence) Array.Clear(presence, i, n);
                i += n;
            }
        }
        // Plan a shrink in bounded cancellation checkpoints before the commit point.
        for (int remain = trim; remain > 0; remain -= Math.Min(remain, RangeChunk))
            context.CheckCancellation();
        context.CheckCancellation();

        if (kind == RangeWrite.Set)
        {
            elements[index] = value;
            if (presence != null) presence[index] = true;
        }
        else if (kind == RangeWrite.Delete)
        {
            elements[index] = TsValue.Void;
            presence![index] = false;
        }

        if (grow)
        {
            _elements = elements;
            _elementCharge = new BufferCharge(heap);
        }
        if (replacePresence)
        {
            _presence = presence;
            _presenceCharge = new BufferCharge(heap);
        }
        _count = newCount;
        _growthHeap = heap;
        if (delta != 0) heap.AccountArrayBuffers(delta);

        // Once Count publishes a shrink, these slots are dead. Finish bounded
        // cleanup without throwing after commit; the next operation sees cancellation.
        for (int i = newCount; i < oldCount;)
        {
            int n = Math.Min(RangeChunk, oldCount - i);
            Array.Clear(elements, i, n);
            if (presence != null) Array.Clear(presence, i, n);
            i += n;
        }
    }

    private static void CopyInChunks<T>(T[] from, T[] to, int count, RangeContext context)
    {
        for (int i = 0; i < count;)
        {
            context.CheckCancellation();
            int n = Math.Min(RangeChunk, count - i);
            Array.Copy(from, i, to, i, n);
            i += n;
        }
    }

    private static void FillPrefix(bool[] presence, int count, RangeContext context)
    {
        for (int i = 0; i < count;)
        {
            context.CheckCancellation();
            int n = Math.Min(RangeChunk, count - i);
            Array.Fill(presence, true, i, n);
            i += n;
        }
    }
}
