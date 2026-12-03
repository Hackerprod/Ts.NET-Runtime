using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

// RT-87: accessors reached by name (through an interface, `any`, a union, a type parameter,
// a computed key or a destructuring).
public sealed partial class Interpreter
{
    private static void BrandClassAccessors(TsObject obj, BytecodeModule module)
    {
        var accessors = module.Accessors;
        if (accessors.Any)
            obj.HasClassAccessors = accessors.For(obj.TypeName) != null;
    }

    // An own field wins over the accessor.
    private static bool TryClassAccessor(TsValue receiver, string name, BytecodeModule module, out AccessorPair pair)
    {
        if (receiver is TsObjectValue { Value: { HasClassAccessors: true } obj } && !obj.Fields.ContainsKey(name))
            return module.Accessors.TryFind(obj.TypeName, name, out pair);
        pair = default;
        return false;
    }

    // `o[k]` with a primitive key. An object key is not converted to look for an accessor.
    private static bool TryElementAccessor(TsValue receiver, TsValue key, BytecodeModule module,
        out string name, out AccessorPair pair)
    {
        if (receiver is TsObjectValue { Value.HasClassAccessors: true } &&
            key is TsStringValue or TsInt32Value or TsInt64Value or TsUInt64Value or TsBigIntValue or
                TsFloat32Value or TsFloat64Value or TsDecimalValue or TsBoolValue or TsNull or TsVoid)
        {
            name = ToPropertyKey(key);
            return TryClassAccessor(receiver, name, module, out pair);
        }
        name = "";
        pair = default;
        return false;
    }

    // The sites below run an accessor from native code, so each one is a native re-entry.
    private TsValue InvokeAccessor(int ordinal, TsValue[] args, BytecodeModule module, ExecutionContext ctx, CallFrame caller)
    {
        var function = module.Functions[ordinal];
        _profile.RecordCall(module.Name, function.Name);
        return ExecuteManagedFrame(function, CreateCallFrame(function, caller, args, ctx), module, ctx);
    }

    private TsValue ReadThroughGetter(AccessorPair pair, TsValue receiver, BytecodeModule module,
        ExecutionContext ctx, CallFrame caller) =>
        pair.Getter < 0 ? TsValue.Void : InvokeAccessor(pair.Getter, [receiver], module, ctx, caller);

    // "I::f" and "f" name the same member of the receiver.
    private static string MemberSelector(string callee)
    {
        int at = callee.LastIndexOf("::", StringComparison.Ordinal);
        return at < 0 ? callee : callee[(at + 2)..];
    }

    // The value the getter returns is called like a function held in a field.
    private TsValue CallAccessorResult(AccessorPair pair, string name, TsValue[] args, BytecodeModule module,
        ExecutionContext ctx, CallFrame caller)
    {
        if (ReadThroughGetter(pair, args[0], module, ctx, caller) is not TsFunctionValue callable)
            throw Builtins.ArrayScriptError("TypeError", $"{name} is not a function");
        var receiver = NativeDate.GetIntrinsicMethod(callable) is not null || NativeMap.IsIntrinsicReference(callable)
            ? args[0] : null;
        return TryInvokeStringCallable(callable, args.AsSpan(1), module, ctx, caller, out var text)
            ? text : InvokeCallable(callable, args[1..], module, ctx, caller, receiver);
    }

    // Object.assign onto a class instance calls its setters; null when the target has no accessors.
    private Func<string, TsValue, bool>? AssignmentSetters(string name, TsValue[] args, BytecodeModule module,
        ExecutionContext ctx, CallFrame caller)
    {
        if (name != NativeObjectKeys.AssignName || args.Length == 0 ||
            args[0] is not TsObjectValue { Value.HasClassAccessors: true } target)
            return null;
        return (key, value) =>
        {
            if (!TryClassAccessor(target, key, module, out var pair))
                return false;
            if (pair.Setter < 0)
                throw GetterOnlyError(target, key);
            InvokeAccessor(pair.Setter, [target, value], module, ctx, caller);
            return true;
        };
    }

    // A typed access calls the accessor of the static class; the receiver's class may redeclare it.
    // The typed template tag lane holds the function itself instead of a call by name.
    private static bool TryOverriddenBody(BytecodeFunction body, TsValue receiver, BytecodeModule module, out int target)
    {
        target = -1;
        if (module.Accessors.Overridden is not { } overridden || receiver is not TsObjectValue { Value.HasClassAccessors: true })
            return false;
        int ordinal = Array.IndexOf(module.Functions, body);
        return ordinal >= 0 && overridden[ordinal] is { } accessor &&
            module.Accessors.TryOverride(accessor, ordinal, receiver, out target);
    }

    private static Exception GetterOnlyError(TsValue receiver, string name) => Builtins.ArrayScriptError("TypeError",
        $"Cannot set property {name} of #<{((TsObjectValue)receiver).Value.TypeName}> which has only a getter");

    // Pushes an inline (script-to-script) frame, so accessor recursion is bounded by the total call
    // depth alone. The caller of this method continues in the returned frame.
    private CallFrame EnterAccessor(int ordinal, TsValue[] args, bool discard, BytecodeModule module,
        ExecutionContext ctx, CallFrame caller)
    {
        var function = module.Functions[ordinal];
        _profile.RecordCall(module.Name, function.Name);
        var frame = CreateCallFrame(function, caller, args, ctx);
        frame.DiscardResult = discard;
        PushInlineFrame(ctx, frame);
        return frame;
    }
}
