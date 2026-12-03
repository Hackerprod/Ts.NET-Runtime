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
