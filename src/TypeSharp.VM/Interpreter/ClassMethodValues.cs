using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using MethodOperand = TypeSharp.IR.MethodOperand;

namespace TypeSharp.VM.Interpreter;

// RT-97: methods read as values.
public sealed partial class Interpreter
{
    // The method of the receiver's class that answers `name`: that of an instance a script `new`
    // created, without an own member of that name, declared by its class or by the nearest ancestor
    // the image can follow.
    private static bool TryFindMethod(TsValue receiver, string name, BytecodeModule module, out int ordinal)
    {
        ordinal = -1;
        return receiver is TsObjectValue { Value: { IsScriptInstance: true } instance } && instance.TypeName != "Object" &&
            module.Methods.For(instance.TypeName).Methods.TryGetValue(name, out ordinal) &&
            !instance.Fields.ContainsKey(name);
    }

    private static bool TryReadMethod(TsValue receiver, string name, BytecodeModule module, ExecutionContext context,
        out TsValue value)
    {
        value = TsValue.Void;
        if (!TryFindMethod(receiver, name, module, out int ordinal))
            return false;
        value = NewMethodValue(ordinal, module, context);
        return true;
    }

    private static TsFunctionValue NewMethodValue(int ordinal, BytecodeModule module, ExecutionContext context)
    {
        var value = NewStringTrackableCallable(module.Functions[ordinal].Name, null, module, context, closure: false);
        value.IsMethodValue = true;
        return value;
    }

    // The receiver a call hands to a value: only a method read as a value takes it.
    private static TsValue? MethodReceiver(TsValue callable, TsValue receiver) =>
        callable is TsFunctionValue { IsMethodValue: true } ? receiver : null;

    // The CALL of `x.m?.(...)` or `x.m(...xs)`. A method value runs with the receiver as `this`, as a
    // frame of its own; any other value is called as a value. Returns the frame it pushed, or null when
    // the value of the call is already on the caller's stack.
    private CallFrame? EnterApply(string operand, int argCount, BytecodeModule module, ExecutionContext context,
        CallFrame caller)
    {
        bool spread = operand == MethodOperand.ApplySpread;
        if (argCount < 2 || spread && argCount != 3)
            throw new InvalidOperationException($"Function '{operand}' not found");
        TsValue[] args;
        if (spread)
            args = ToArgumentArray(caller.Pop());
        else
        {
            args = new TsValue[argCount - 2];
            for (int i = args.Length - 1; i >= 0; i--)
                args[i] = caller.Pop();
        }
        var callee = caller.Pop();
        var receiver = caller.Pop();
        if (callee is TsFunctionValue { IsMethodValue: true } method &&
            module.FunctionIndex.TryGetValue(method.FunctionName, out int ordinal))
        {
            var function = module.Functions[ordinal];
            _profile.RecordCall(module.Name, function.Name);
            var frame = CreateCallFrame(function, caller, [receiver, .. args], context, null, receiver);
            if (function.IsGenerator)
            {
                caller.Push(new TsGeneratorValue(module, frame));
                return null;
            }
            PushInlineFrame(context, frame);
            return frame;
        }
        if (callee is not TsFunctionValue)
            throw NotAFunctionError(callee);
        caller.Push(InvokeCallableCore(callee, args, module, context, caller, MethodReceiver(callee, receiver),
            generatorMemberReference: false, ordinaryDynamic: !spread));
        return null;
    }

    // A typed read `x.m` of a class method: the own member of the receiver, else the method of its
    // class, else the declared one, which was loaded for this site.
    private TsValue ReadMethodValue(string operand, TsValue receiver, TsValue declared, BytecodeModule module,
        ExecutionContext context, CallFrame caller)
    {
        if (!MethodOperand.TryParseMethodValue(operand, out var member) || declared is not TsFunctionValue loaded)
            throw new InvalidOperationException($"Function '{operand}' not found");
        // A tag lookup inside a getter keeps the callable its proof names.
        if (caller.IsTaggedGetterLookup || caller.TypedDotGetterImage != null)
            return declared;
        if (receiver is TsNull or TsVoid)
            return context.ThrowOnNullishRead ? throw NullishReadError(receiver, member) : declared;
        if (receiver is not TsObjectValue { Value: var target })
            return declared;
        if (TryClassAccessor(receiver, member, module, out var accessor))
            return ReadThroughGetter(accessor, receiver, module, context, caller);
        if (target.Fields.TryGetValue(member, out var own))
            return own;
        // No function bears the name of an abstract or body-less optional method.
        bool bodyless = !module.FunctionIndex.ContainsKey(loaded.FunctionName);
        if (!target.IsScriptInstance || target.TypeName == "Object")
            return bodyless ? TsValue.Void : declared;
        var members = module.Methods.For(target.TypeName);
        if (!members.Methods.TryGetValue(member, out int ordinal))
        {
            if (!bodyless)
                return declared;
            ordinal = module.Methods.ResolveSuper(MethodOperand.SuperWalk, target.TypeName, member);
            if (ordinal < 0)
                return members.Complete ? TsValue.Void : declared;
        }
        // The loaded value is new and already names this function; builtin references are shared.
        if (loaded.StringImage != null && module.Functions[ordinal].Name == loaded.FunctionName)
        {
            loaded.IsMethodValue = true;
            return loaded;
        }
        return NewMethodValue(ordinal, module, context);
    }
}
