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
        value = MethodValue(ordinal, module, context);
        return true;
    }

    private static TsFunctionValue MethodValue(int ordinal, BytecodeModule module, ExecutionContext context)
    {
        if (context.IsDisposed)
            return NewMethodValue(ordinal, module, context);
        var values = context.MethodValues(module);
        return values[ordinal] ??= NewMethodValue(ordinal, module, context);
    }

    private static TsFunctionValue NewMethodValue(int ordinal, BytecodeModule module, ExecutionContext context)
    {
        var value = NewStringTrackableCallable(module.Functions[ordinal].Name, null, module, context, closure: false);
        value.IsMethodValue = true;
        return value;
    }

    private static TsValue MethodName(TsFunctionValue method) => TsValue.FromString(
        method.FunctionName[(method.FunctionName.LastIndexOf("::", StringComparison.Ordinal) + 2)..]);

    // The LOAD_FUNC of a typed read followed by its CALL: when the class of the receiver answers, both
    // run at once and the declared method is never created. A getter that resolves a tag keeps both.
    private bool TryFuseMethodValue(byte[] bytecode, string[] strings, BytecodeModule module, ExecutionContext context,
        CallFrame frame)
    {
        int at = frame.InstructionPointer;
        if (at + 9 > bytecode.Length || bytecode[at] != Opcodes.Call || frame.IsTaggedGetterLookup ||
            frame.TypedDotGetterImage != null || context.IsDisposed)
            return false;
        int next = at + 1;
        int constant = ReadInt32(bytecode, ref next);
        if ((uint)constant >= (uint)strings.Length || strings[constant].Length == 0 || strings[constant][0] != '\u0001')
            return false;
        var operand = frame.Function.MemberOperandAt(constant);
        if (operand.Kind != MemberOperandKind.MethodValue ||
            frame.Peek() is not TsObjectValue { Value: { IsScriptInstance: true } instance } ||
            instance.TypeName == "Object" || instance.Fields.ContainsKey(operand.Member))
            return false;
        // An accessor of that name comes first.
        if (instance.HasClassAccessors && module.Accessors.TryFind(instance.TypeName, operand.Member, out _))
            return false;
        int ordinal = operand.Select(module.Methods, instance.TypeName);
        if (ordinal < 0)
            return false;
        context.IncrementInstruction();
        frame.InstructionPointer = at + 9;
        frame.Pop();
        frame.Push(MethodValue(ordinal, module, context));
        return true;
    }

    // Members every object inherits in JavaScript, which no table of the image lists.
    private static readonly HashSet<string> ObjectMembers = new(StringComparer.Ordinal)
    {
        "constructor", "hasOwnProperty", "isPrototypeOf", "propertyIsEnumerable", "toLocaleString", "toString",
        "valueOf", "__proto__", "__defineGetter__", "__defineSetter__", "__lookupGetter__", "__lookupSetter__",
    };

    // Whether a miss means the receiver really lacks the member: a plain object, or an instance whose
    // whole class chain the image knows.
    private static bool LacksMember(TsValue receiver, string name, BytecodeModule module)
    {
        if (receiver is not TsObjectValue { Value: { NativeStringBacking: null, NativeDateTimestamp: null,
                NativeUrlSearchParams: null } target } || ObjectMembers.Contains(name))
            return false;
        if (target.TypeName == "Object")
            return true;
        if (!target.IsScriptInstance)
            return false;
        var members = module.Methods.For(target.TypeName);
        return members.Complete && !members.Methods.ContainsKey(name) &&
            !module.FunctionIndex.ContainsKey(target.TypeName + "::" + name);
    }

    // The CALL of a read of an interface method as a value: the member of the receiver, undefined when
    // it surely lacks it, else the receiver itself, as images without this operand give. Returns the
    // frame of a getter it entered, or null when the value is already on the caller's stack.
    private CallFrame? ReadInterfaceMember(MemberOperand operand, int argCount, BytecodeModule module,
        ExecutionContext context, CallFrame caller)
    {
        if (argCount != 1)
            throw new InvalidOperationException($"Function '{MethodOperand.InterfaceRead(operand.Member)}' not found");
        var name = operand.Member;
        var receiver = caller.Pop();
        if (receiver is TsNull or TsVoid)
        {
            if (context.ThrowOnNullishRead)
                throw NullishReadError(receiver, name);
            caller.Push(receiver);
            return null;
        }
        if (TryClassAccessor(receiver, name, module, out var accessor))
        {
            if (accessor.Getter >= 0)
                return EnterAccessor(accessor.Getter, [receiver], discard: false, module, context, caller);
            caller.Push(TsValue.Void);
            return null;
        }
        if (receiver is TsObjectValue { Value: var target })
        {
            if (target.Fields.TryGetValue(name, out var own))
            {
                caller.Push(own);
                return null;
            }
            if (target.IsScriptInstance && target.TypeName != "Object" &&
                operand.Select(module.Methods, target.TypeName) is >= 0 and var ordinal)
            {
                caller.Push(MethodValue(ordinal, module, context));
                return null;
            }
        }
        var value = receiver switch
        {
            TsStringValue text => NativeString.Read(text, name),
            TsObjectValue { Value.NativeDateTimestamp: not null } date => ReadDateLocalProperty(date, name, module),
            _ => ReadFieldValue(receiver, name),
        };
        caller.Push(value is not TsVoid || LacksMember(receiver, name, module) ? value : receiver);
        return null;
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
        // The callee lies under the arguments. A method value takes them after its receiver.
        int below = spread ? 2 : argCount - 1;
        int first = caller.StackPointer >= below && caller.Stack[caller.StackPointer - below] is
            TsFunctionValue { IsMethodValue: true } ? 1 : 0;
        TsValue[] args;
        if (spread)
        {
            args = ToArgumentArray(caller.Pop(), context);
            if (first != 0)
                args = [TsValue.Void, .. args];
        }
        else
        {
            args = new TsValue[first + argCount - 2];
            for (int i = args.Length - 1; i >= first; i--)
                args[i] = caller.Pop();
        }
        var callee = caller.Pop();
        var receiver = caller.Pop();
        if (first != 0 && module.FunctionIndex.TryGetValue(((TsFunctionValue)callee).FunctionName, out int ordinal))
        {
            var function = module.Functions[ordinal];
            _profile.RecordCall(module.Name, function.Name);
            args[0] = receiver;
            var frame = CreateCallFrame(function, caller, args, context, null, receiver);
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
        caller.Push(InvokeCallableCore(callee, first == 0 ? args : args[1..], module, context, caller, MethodReceiver(callee, receiver),
            generatorMemberReference: false, ordinaryDynamic: !spread));
        return null;
    }

    // A typed read `x.m` of a class method: the own member of the receiver, else the method of its
    // class, else the declared one, which was loaded for this site.
    private TsValue ReadMethodValue(string member, TsValue receiver, TsValue declared, BytecodeModule module,
        ExecutionContext context, CallFrame caller)
    {
        if (declared is not TsFunctionValue loaded)
            throw new InvalidOperationException($"Function '{MethodOperand.MethodValue(member)}' not found");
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
        return MethodValue(ordinal, module, context);
    }
}
