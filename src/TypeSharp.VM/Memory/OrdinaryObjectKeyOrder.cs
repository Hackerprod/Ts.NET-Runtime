using TypeSharp.VM.Interpreter;
using VmContext = TypeSharp.VM.Interpreter.ExecutionContext;

namespace TypeSharp.VM.Memory;

// Explicit literal and parser origins only. This is a live side view, not the
// dictionary used by reads, copies, JSON serialization, or for-in.
internal sealed class OrdinaryObjectKeyOrder
{
    private const long HeaderBytes = 80;
    private const long EntryBytes = 48;
    private readonly TsHeap _heap;
    private readonly long _epoch;
    private readonly object _identity;
    private Entry? _last;

    internal sealed class Entry(string text)
    {
        internal readonly string Text = text;
        internal Entry? Next;
    }

    internal Entry? First { get; private set; }
    internal int Count { get; private set; }

    private OrdinaryObjectKeyOrder(VmContext context)
    {
        _heap = context.Heap;
        _epoch = _heap.ArrayChargeEpoch;
        _identity = context.MathIdentity;
    }

    internal static OrdinaryObjectKeyOrder Create(VmContext context)
    {
        NativeObjectKeys.CheckSpace(context, HeaderBytes);
        var order = new OrdinaryObjectKeyOrder(context);
        context.Heap.AccountObjectKeys(HeaderBytes);
        return order;
    }

    internal bool IsCurrent(VmContext context) =>
        !context.IsDisposed && ReferenceEquals(context.MathIdentity, _identity) &&
        ReferenceEquals(context.Heap, _heap) && _heap.ArrayChargeEpoch == _epoch;

    internal void Append(string name, VmContext context)
    {
        NativeObjectKeys.CheckSpace(context, EntryBytes);
        var entry = new Entry(name);
        if (_last == null) First = entry;
        else _last.Next = entry;
        _last = entry;
        Count++;
        _heap.AccountObjectKeys(EntryBytes);
    }

    internal void Remove(string name, VmContext context)
    {
        Entry? previous = null;
        for (var entry = First; entry != null; entry = entry.Next)
        {
            // Ordinal comparison at equal lengths can read each UTF-16 unit.
            // Preflight that upper bound before passing it to the CLR.
            NativeObjectKeys.Debit(context, 1L + (entry.Text.Length == name.Length ? name.Length : 0));
            if (!string.Equals(entry.Text, name, StringComparison.Ordinal))
            {
                previous = entry;
                continue;
            }
            context.CheckCancellation();
            if (previous == null) First = entry.Next;
            else previous.Next = entry.Next;
            if (ReferenceEquals(entry, _last)) _last = previous;
            Count--;
            _heap.AccountObjectKeys(-EntryBytes);
            return;
        }
    }

    internal void Release(VmContext context)
    {
        if (IsCurrent(context))
            _heap.AccountObjectKeys(-checked(HeaderBytes + EntryBytes * Count));
    }
}
