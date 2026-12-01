using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

internal static class NativePromiseStatics
{
    internal static TsPromiseValue Resolve(TsValue value, BytecodeModule module, ExecutionContext context)
    {
        if (value is TsVoid or TsNull or TsBoolValue or TsStringValue or
            TsInt32Value or TsInt64Value or TsUInt64Value or TsFloat32Value or TsFloat64Value or
            TsDecimalValue or TsBigIntValue)
            return TsPromiseValue.Resolved(value);

        // The literal seal must belong to this exact image and context. The
        // display name alone cannot prove the allocation, and own slots are
        // checked for presence only, without executing or reading one.
        if (value is TsObjectValue literal &&
            literal.Value is { TypeName: "Object", TaggedAllocation: null, Uint8LengthOrigin: null } &&
            Interpreter.CanUseOrdinaryIndexReceiver(literal, module, context) &&
            !literal.Value.Fields.ContainsKey("then"))
            return TsPromiseValue.Resolved(value);

        const string message = "Promise.resolve requires a primitive or live ordinary object literal without an own then property";
        var error = new TsObject("TypeError");
        error.SetField("name", TsValue.FromString("TypeError"));
        error.SetField("message", TsValue.FromString(message));
        throw new TsThrownException(TsValue.FromObject(error));
    }
}
