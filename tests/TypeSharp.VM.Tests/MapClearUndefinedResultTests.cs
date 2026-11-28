using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using TypeSharp.Semantics.Symbols;
using TypeSharp.Semantics.TypeSystem;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Xunit.Abstractions;

namespace TypeSharp.VM.Tests;

public sealed class MapClearUndefinedResultTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("mutation-only-control", false, 0)]
    [InlineData("strict-undefined", true, 1)]
    public void MapClear_EmptiesReceiverAndReturnsUndefined(string row, bool checkReturn, int expectedTag)
    {
        const string source = """
            function main(values: Map<string, int32>, checkReturn: boolean): int32 {
                let result: any = values.clear();
                if (checkReturn) {
                    if (result === undefined) {
                        if (result === null) return 3;
                        return 1;
                    }
                    if (result === null) return 2;
                    return 3;
                }
                return 0;
            }
            """;

        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(source).Tokenize());
        var binder = new TypeSharp.Semantics.Binder.Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);

        var ir = new IRGenerator().Generate(bound);
        var main = Assert.Single(ir.Functions, item => item.Name == "main");
        var owner = MapTypedRouteAssertions.Owner(bound, "main");
        var body = Assert.IsType<BoundBlockStatement>(owner.Body);
        var original = Assert.IsType<BoundCallExpression>(Assert.IsType<BoundVariableDeclaration>(body.Statements[0]).Initializer);
        var call = MapTypedRouteAssertions.Require(main, owner, original, "clear", []);
        var target = Assert.IsType<string>(call.OperandObject);
        var bytecode = BytecodeCompiler.Compile(ir);

        var values = new TsMap();
        var oldKey = TsValue.FromString("old");
        var newKey = TsValue.FromString("new");
        values.Set(oldKey, TsValue.FromInt32(7));
        var oldBefore = values.Contains(oldKey);
        var countBefore = values.Count;
        Assert.True(oldBefore);
        Assert.Equal(1, countBefore);

        var vm = new TypeSharp.VM.Interpreter.Interpreter();
        var result = vm.Execute(bytecode, "main", [new TsMapValue(values), TsValue.FromBool(checkReturn)]);
        var oldAfter = values.Contains(oldKey);
        var countAfter = values.Count;
        Assert.False(oldAfter);
        Assert.Equal(0, countAfter);

        values.Set(newKey, TsValue.FromInt32(9));
        var newAfterReuse = values.Contains(newKey);
        var oldAfterReuse = values.Contains(oldKey);
        var countAfterReuse = values.Count;
        var newValue = Assert.IsType<TsInt32Value>(values.Get(newKey)).Value;
        Assert.True(newAfterReuse);
        Assert.False(oldAfterReuse);
        Assert.Equal(1, countAfterReuse);
        Assert.Equal(9, newValue);

        var actualTag = Assert.IsType<TsInt32Value>(result).Value;
        output.WriteLine($"Map.clear row={row}; parser/binder=0/0; target={target}; argc={call.Operand1}; before(old={oldBefore},count={countBefore}); after(old={oldAfter},count={countAfter}); reuse(new={newAfterReuse},old={oldAfterReuse},count={countAfterReuse},int32Value={newValue}); expectedTag={expectedTag}; actualTag={actualTag}");
        Assert.Equal(expectedTag, actualTag);
    }
}


// Candidate-side assertion of the actual producer chain, not an accepted
// alternate to the independently preserved old raw/qualified storage ABI.
internal static class MapTypedRouteAssertions
{
    internal const string Helper = "Map::<invoke-member-reference>";

    internal static BoundFunctionDeclaration Owner(BoundSourceFile module, string name) =>
        Assert.Single(module.Members.OfType<BoundFunctionDeclaration>(), f => f.Symbol.Name == name);

    internal static Instruction Require(FunctionIR ir, BoundFunctionDeclaration owner, BoundCallExpression source,
        string selector, int[] argumentSlots, string[]? namedCaptures = null)
    {
        Assert.Equal(owner.Symbol.Name, ir.Name);
        var member = Assert.IsType<BoundMemberAccessExpression>(source.Callee);
        var method = Assert.IsType<MethodSymbol>(member.Member);
        Assert.Equal("Map", method.DeclaringClassName);
        Assert.Equal(selector, method.Name);
        Assert.IsType<TsMapType>(member.Object.Type);
        Assert.Same(owner.Symbol.Parameters[0], Assert.IsType<BoundVariableExpression>(member.Object).Symbol);

        var all = ir.Blocks.SelectMany(x => x.Instructions).ToArray();
        Assert.DoesNotContain(all, x => x.Opcode is Opcode.CallVirt or Opcode.CallDynamic or Opcode.CallDynamicArray);
        Assert.Single(all, x => x.Opcode == Opcode.LoadArg && x.Operand0 == 0);
        var bridge = Assert.Single(all, x => x.Opcode == Opcode.Call);
        Assert.Equal(Helper, Assert.IsType<string>(bridge.OperandObject));
        Assert.Equal(3, bridge.Operand1);
        var block = Assert.Single(ir.Blocks, b => b.Instructions.Contains(bridge));
        int after = block.Instructions.IndexOf(bridge) + 1;

        // Derive each closure's exact target and capture order from the actual
        // lambda passed by this bound source site. Each capture load must use
        // its parent's real parameter-box slot, not merely any closure symbol.
        BoundLambdaExpression? lambda = null;
        int[] boxes = [];
        if (namedCaptures is not null)
        {
            Assert.Empty(argumentSlots);
            lambda = Assert.IsType<BoundLambdaExpression>(Assert.Single(source.Arguments));
            Assert.Equal(namedCaptures.OrderBy(s => s), lambda.Function.CapturedVariables.Select(s => s.Name).OrderBy(s => s));
            boxes = lambda.Function.CapturedVariables.Select(sym =>
            {
                int arg = owner.Symbol.Parameters.IndexOf(Assert.IsType<ParameterSymbol>(sym));
                Assert.InRange(arg, 0, owner.Symbol.Parameters.Count - 1);
                return ArgumentBox(all, arg);
            }).ToArray();
        }
        else
        {
            Assert.Equal(argumentSlots.Length, source.Arguments.Count);
            for (int i = 0; i < argumentSlots.Length; i++)
                Assert.Same(owner.Symbol.Parameters[argumentSlots[i]], Assert.IsType<BoundVariableExpression>(source.Arguments[i]).Symbol);
        }

        bool boxed = owner.Symbol.Parameters[0].IsCaptured;
        int prefix = boxed ? 7 : 6; // through NewArray(0)
        int count = prefix + (lambda is null ? argumentSlots.Length * 3 : 3 + boxes.Length) + 1;
        Assert.True(after >= count);
        var site = block.Instructions.Skip(after - count).Take(count).ToArray();
        int at = 0;
        Instruction Take(Opcode opcode)
        {
            var op = site[at++];
            Assert.Equal(opcode, op.Opcode);
            return op;
        }

        if (boxed)
        {
            Assert.Equal(ArgumentBox(all, 0), Take(Opcode.LoadLocal).Operand0);
            Assert.Equal("v", Assert.IsType<string>(Take(Opcode.LoadField).OperandObject));
        }
        else Assert.Equal(0, Take(Opcode.LoadArg).Operand0);
        int receiver = Take(Opcode.StoreLocal).Operand0;
        Assert.Equal(receiver, Take(Opcode.LoadLocal).Operand0);
        Assert.Equal(receiver, Take(Opcode.LoadLocal).Operand0);
        Assert.Equal(selector, Assert.IsType<string>(Take(Opcode.LoadField).OperandObject));
        Assert.Equal(0, Take(Opcode.NewArray).Operand0);

        if (lambda is not null)
        {
            Take(Opcode.Dup);
            foreach (int box in boxes) Assert.Equal(box, Take(Opcode.LoadLocal).Operand0);
            var closure = Take(boxes.Length == 0 ? Opcode.LoadFunc : Opcode.MakeClosure);
            Assert.Equal(lambda.Function.Symbol.Name, Assert.IsType<string>(closure.OperandObject));
            Assert.Equal(boxes.Length, closure.Operand1);
            Take(Opcode.ArrayAppend);
        }
        else foreach (int arg in argumentSlots)
        {
            Take(Opcode.Dup);
            Assert.Equal(arg, Take(Opcode.LoadArg).Operand0);
            Take(Opcode.ArrayAppend);
        }

        Assert.Same(bridge, Take(Opcode.Call));
        Assert.Equal(site.Length, at);
        return bridge;
    }

    private static int ArgumentBox(Instruction[] ops, int arg)
    {
        int i = Assert.Single(Enumerable.Range(2, ops.Length - 4),
            pos => ops[pos].Opcode == Opcode.LoadArg && ops[pos].Operand0 == arg
                && ops[pos - 2].Opcode == Opcode.NewObject && ops[pos - 2].OperandObject is "$Box"
                && ops[pos - 2].Operand1 == 0 && ops[pos - 1].Opcode == Opcode.Dup
                && ops[pos + 1].Opcode == Opcode.StoreField && ops[pos + 1].OperandObject is "v"
                && ops[pos + 2].Opcode == Opcode.StoreLocal);
        return ops[i + 2].Operand0;
    }
}
