using TypeSharp.Interop.Marshalling;
using TypeSharp.IR;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

// RT-25: absent own property reads undefined (TsVoid), explicit null stays TsNull.
public sealed class AbsentIsUndefinedVmTests
{
    private static BytecodeModule Compile(string code)
    {
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(code).Tokenize());
        var tree = parser.Parse();
        Assert.Empty(parser.Diagnostics);
        var binder = new TypeSharp.Semantics.Binder.Binder();
        var bound = binder.Bind(tree);
        Assert.Empty(binder.Diagnostics.All.Where(d => d.Severity == TypeSharp.Syntax.Diagnostics.DiagnosticSeverity.Error));
        return BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
    }

    private static string Text(string code, string entry = "main", TsValue[]? args = null, Vm? vm = null)
    {
        vm ??= new Vm();
        return Assert.IsType<TsStringValue>(vm.Execute(Compile(
            "function J(a: any[]): string { return a.join(\",\"); }\n" + code), entry, args)).Value;
    }

    [Fact]
    public void AbsentReadIsVoidAndNullStaysNullAtTheValueLevel()
    {
        var bag = new TsHeap().AllocateObject("Object");
        bag.SetField("n", TsValue.Null);
        var vm = new Vm();
        var module = Compile("function main(o: any): any { return o.missing; } function nul(o: any): any { return o.n; }");
        Assert.Same(TsValue.Void, vm.Execute(module, "main", [TsValue.FromObject(bag)]));
        Assert.Same(TsValue.Null, vm.Execute(module, "nul", [TsValue.FromObject(bag)]));
        Assert.Same(TsValue.Void, bag.GetField("missing"));
        Assert.Same(TsValue.Null, bag.GetField("n"));
    }

    [Fact]
    public void ArrayAndNativeUnknownMembersAreUndefined()
    {
        Assert.Equal("true,false,true,true,true", Text("""
            function main(): string {
                const a: any = [1];
                const s: any = new Set<number>();
                const f: any = 5;
                return J([a.foo === undefined, a[5] === null, s.foo === undefined, f.foo === undefined, a.foo == null]);
            }
            """));
    }

    [Fact]
    public void InOnArraysIsOwnPresence()
    {
        Assert.Equal("false,true,true,false,false", Text("""
            function main(): string {
                const a: any = [1];
                a[2] = undefined;
                return J(["foo" in a, "length" in a, "2" in a, "1" in a, "7" in a]);
            }
            """));
    }

    [Fact]
    public void RecordGroupPatternAndJsonConsistency()
    {
        Assert.Equal("{\"g\":[4]}", Text("""
            function main(): string {
                const g: Record<string, number[]> = {};
                const k = "g";
                if (g[k] === undefined) { g[k] = []; }
                g[k].push(4);
                return JSON.stringify(g);
            }
            """));
        Assert.Equal("{\"members\":null},true,true,false,undefined", Text("""
            class Lobby { members: any[] | null = null; owner: string; }
            function main(): string {
                const l = new Lobby();
                const v: any = l;
                return J([JSON.stringify(l), l.members === null, v.owner === undefined, "owner" in v, typeof v.owner]);
            }
            """));
    }

    [Fact]
    public void TypedNumberCompareAgainstNullishLiteralsUsesGenericEquality()
    {
        Assert.Equal("false,false,false,true,true,false,false", Text("""
            function main(): string {
                const z: int32 = 0;
                const l: int64 = 0;
                return J([z === undefined, z === null, z == null, z != null, 5 !== undefined, l === undefined, l == null]);
            }
            """));
        Assert.Equal("false,false,true,false,false", Text("""
            function nul(n: number | null): any { return [n === null, n == null, n !== null]; }
            function und(n: number | undefined): any { return [n === undefined, n == null]; }
            function main(): string {
                const a: number | null = 0;
                const b: number | undefined = 0;
                return J(nul(a)) + "," + J(und(b));
            }
            """));
    }

    [Fact]
    public void UninitialisedIntegerFieldsAreUndefinedButInitialisedZeroIsNot()
    {
        Assert.Equal("true,true,false,false", Text("""
            class N { a: int32; b: int64; z: float64 = 0; q: int32 = 0; }
            function main(): string {
                const n = new N();
                return J([n.a === undefined, n.b === undefined, n.z === undefined, n.q === undefined]);
            }
            """));
    }

    [Fact]
    public void HostFunctionObjectKeepsExplicitNullAndReportsAbsentAsUndefined()
    {
        var vm = new Vm();
        vm.RegisterHostFunction("rt25.getObj", (_, _) => Marshaller.FromManaged(new HostBag()));
        var host = new TsFunctionValue("rt25.getObj");
        Assert.Equal("true,true,false,true,true", Text("""
            function main(f: any): string {
                const x: any = f();
                return J([x.NullProp === null, x.absent === undefined, x.absent === null, x.absent == null, x.NullProp == null]);
            }
            """, args: [host], vm: vm));

        var wrapped = Assert.IsType<TsObjectValue>(Marshaller.FromManaged(new HostBag()));
        Assert.IsType<TsVoid>(wrapped.Value.GetField("absent"));
        Assert.Null(Marshaller.ToManaged(wrapped.Value.GetField("absent"), typeof(object)));
        Assert.IsType<TsNull>(wrapped.Value.GetField("NullProp"));
    }

    private sealed class HostBag
    {
        public string? NullProp { get; set; }
    }
}
