using TypeSharp.Semantics.Binder;
using TypeSharp.Semantics.Symbols;
using TypeSharp.Semantics.TypeSystem;
using TypeSharp.Syntax;

namespace TypeSharp.IR;

// RT-87: read-then-write forms of members that may be accessors.
public sealed partial class IRGenerator
{
    private void GenerateLogicalAssignment(BoundAssignmentExpression assign, BoundBinaryExpression logical)
    {
        var member = assign.Target as BoundMemberAccessExpression;
        var index = assign.Target as BoundIndexExpression;
        int? objectSlot = null, indexSlot = null;
        if (index != null)
        {
            objectSlot = _tempCounter++;
            indexSlot = _tempCounter++;
            GenerateExpression(index.Object);
            EmitStoreLocal(objectSlot.Value);
            GenerateExpression(index.Index);
            EmitStoreLocal(indexSlot.Value);
        }
        else if (member!.Member is not (FieldSymbol { IsStatic: true } or PropertySymbol { IsStatic: true }))
        {
            objectSlot = _tempCounter++;
            GenerateExpression(member.Object);
            EmitStoreLocal(objectSlot.Value);
        }

        if (index != null)
            GenerateIndex(index, objectSlot, indexSlot);
        else
            GenerateMemberAccess(member!, objectSlot);

        var function = _currentFunction!;
        var writeBlock = function.CreateBlock();
        var keepBlock = function.CreateBlock();
        var endBlock = function.CreateBlock();
        bool nullish = logical.Operator == TokenKind.QuestionQuestion;

        _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
        if (nullish)
            _currentBlock.Instructions.Add(new Instruction(Opcode.NullCheck)); // peeks the copy
        if (logical.Operator == TokenKind.AmpersandAmpersand || nullish)
        {
            EmitBranchTrue(writeBlock.Id);
            EmitBranch(keepBlock.Id);
        }
        else
        {
            EmitBranchTrue(keepBlock.Id);
            EmitBranch(writeBlock.Id);
        }

        _currentBlock = keepBlock;
        if (nullish)
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop)); // the copy under the test
        EmitBranch(endBlock.Id);

        _currentBlock = writeBlock;
        if (nullish)
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop)); // the old value
        int valueSlot = _tempCounter++;
        GenerateExpression(logical.Right);
        EmitStoreLocal(valueSlot);
        if (index != null)
        {
            EmitLoadLocal(objectSlot!.Value);
            EmitLoadLocal(indexSlot!.Value);
            EmitLoadLocal(valueSlot);
            EmitStoreIndex(index.IsMapStorage, IsEligibleErasedMapIndex(index.Object.Type, index.Index),
                assign.IsSourceSimpleIndexWrite && !IsFixedLiteralIndexKey(index.Index));
        }
        else
            EmitMemberStore(member!, objectSlot, valueSlot);
        EmitLoadLocal(valueSlot);
        EmitBranch(endBlock.Id);

        _currentBlock = endBlock;
    }

    // Stores the value of `valueSlot` into the member; leaves the stack unchanged.
    private void EmitMemberStore(BoundMemberAccessExpression member, int? objectSlot, int valueSlot)
    {
        if (member.Member is FieldSymbol { IsStatic: true } staticField)
        {
            EmitLoadLocal(valueSlot);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreGlobal, 0, 0,
                staticField.RuntimeName ?? $"$static:{staticField.Name}"));
            return;
        }
        if (member.Member is PropertySymbol { HasSetter: true, IsAbstract: false } property)
        {
            if (property.IsStatic)
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
            else
                EmitLoadLocal(objectSlot!.Value);
            EmitLoadLocal(valueSlot);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 2, property.SetterName!));
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
            return;
        }
        EmitLoadLocal(objectSlot!.Value);
        EmitLoadLocal(valueSlot);
        _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0,
            member.Member is FieldSymbol field ? field.RuntimeName ?? field.Name : member.Member.Name));
    }

    // `++` / `--` on a property with a getter and a setter.
    private void GenerateAccessorIncrement(BoundUnaryExpression unary, BoundMemberAccessExpression member)
    {
        var operandType = unary.Operand.Type;
        bool isInt64 = operandType == TsType.Int64;
        bool isFloat = operandType == TsType.Float64 || operandType == TsType.Number || operandType == TsType.Float32;
        var addOp = IncrementAddOp(operandType, unary.Operator);
        int? objectSlot = null;
        if (member.Member is not PropertySymbol { IsStatic: true })
        {
            objectSlot = _tempCounter++;
            GenerateExpression(member.Object);
            EmitStoreLocal(objectSlot.Value);
        }
        int valueSlot = _tempCounter++;
        GenerateMemberAccess(member, objectSlot);
        if (unary.IsPrefix)
        {
            EmitConstOne(isInt64, isFloat);
            _currentBlock!.Instructions.Add(AddStep(addOp));
            _currentBlock.Instructions.Add(new Instruction(Opcode.Dup));
        }
        else
        {
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
            EmitConstOne(isInt64, isFloat);
            _currentBlock.Instructions.Add(AddStep(addOp));
        }
        EmitStoreLocal(valueSlot);
        EmitMemberStore(member, objectSlot, valueSlot);
    }
}
