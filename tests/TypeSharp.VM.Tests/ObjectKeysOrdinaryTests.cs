using System.Buffers.Binary;
using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

public sealed class ObjectKeysOrdinaryTests
{
    private const string Native = "<object-keys>::keys";

    [Fact]
    public void OwnPlainOrderAndMutation()
    {
        var module = Compile("""
            function names(): any {
                let x: any = { beta: 1, "4294967295": 2, "01": 3, "4294967294": 4,
                    "2": 5, "0": 6, "-1": 7, " 1": 8, alpha: 9 };
                x.beta = 10; x["gamma"] = 11;
                return Object.keys(x);
            }
            function dot(): any {
                let x: any = { beta: 1, alpha: 2, gamma: 3 };
                delete x.alpha; x.alpha = 4; return Object.keys(x);
            }
            function computed(): any {
                let x = { beta: 1, alpha: 2, gamma: 3 };
                delete x["alpha"]; x["alpha"] = 4; return Object.keys(x);
            }
            function parsed(s: string): any {
                const x = JSON.parse(s);
                delete x.alpha; x.alpha = 4; return Object.keys(x);
            }
            function empty(): any { return Object.keys({}); }
            """);
        var vm = new Vm();
        AssertKeys(vm.Execute(module, "names"),
            "0", "2", "4294967294", "beta", "4294967295", "01", "-1", " 1", "alpha", "gamma");
        AssertKeys(vm.Execute(module, "dot"), "beta", "gamma", "alpha");
        AssertKeys(vm.Execute(module, "computed"), "beta", "gamma", "alpha");
        AssertKeys(vm.Execute(module, "parsed", [TsValue.FromString("""{"beta":1,"alpha":2,"gamma":3,"beta":5}""")]),
            "beta", "gamma", "alpha");
        AssertKeys(vm.Execute(module, "empty"));
    }

    [Fact]
    public void DenseSparseAndUtf16Keys()
    {
        var module = Compile("""
            function empty(): any { return Object.keys([]); }
            function dense(): any { return Object.keys([1, 2]); }
            function sparse(): any {
                let a: any[] = [7]; a[3] = undefined; a[6] = 1; delete a[6]; return Object.keys(a);
            }
            function keys(value: any): any {
                try { return Object.keys(value); }
                catch (e) { const error: any = e; return error.name; }
            }
            function absent(): any {
                try { return Object.keys(); }
                catch (e) { const error: any = e; return error.name; }
            }
            function outside(): any { return keys("a,b".split(",")); }
            """);
        var vm = new Vm();
        AssertKeys(vm.Execute(module, "empty"));
        AssertKeys(vm.Execute(module, "dense"), "0", "1");
        AssertKeys(vm.Execute(module, "sparse"), "0", "3");
        AssertKeys(vm.Execute(module, "keys", [TsValue.FromString("A😀")]), "0", "1", "2");
        AssertKeys(vm.Execute(module, "keys", [TsValue.FromString("")]));
        AssertKeys(vm.Execute(module, "keys", [TsValue.FromBool(true)]));
        AssertKeys(vm.Execute(module, "keys", [TsValue.FromInt32(7)]));
        AssertKeys(vm.Execute(module, "keys", [new TsBigIntValue(7)]));
        Assert.Equal("TypeError", Assert.IsType<TsStringValue>(vm.Execute(module, "keys", [TsValue.Null])).Value);
        Assert.Equal("TypeError", Assert.IsType<TsStringValue>(vm.Execute(module, "keys", [TsValue.Void])).Value);
        Assert.Equal("TypeError", Assert.IsType<TsStringValue>(vm.Execute(module, "absent")).Value);
        Assert.Equal("TypeError", Assert.IsType<TsStringValue>(vm.Execute(module, "outside")).Value);
    }

    [Fact]
    public void NativeSelectionAndOwnScope()
    {
        var module = Compile("""
            function direct(input: any): any { return Object.keys(input); }
            function alias(input: any): any { const a = Object; const b = a; return b.keys(input); }
            function extracted(input: any): any { const a = Object; const k = a.keys; return k(input); }
            function local(): any { const Object = { keys: (x) => 13 }; return Object.keys({ beta: 1 }); }
            function branch(): any {
                let A: any = { keys: (x) => "local" };
                if (false) { A = Object; }
                const B = A; return B.keys({ beta: 1 });
            }
            function json(): any { const j = JSON; const render = j.stringify; return render({ beta: 1 }); }
            function jsonComputed(): any { return JSON["stringify"]({ beta: 1 }); }
            class Item { title: string = "value"; }
            function fences(): any {
                const source = { beta: 1 };
                const spread = { alpha: 2, ...source };
                const emptySpread = { alpha: 2, ...{} };
                emptySpread["gamma"] = 3;
                const { beta, ...rest } = source;
                let failed = 0;
                // Spread and rest results and class instances now enumerate in Fields order.
                const viaSpread = Object.keys(spread).join(","), viaEmpty = Object.keys(emptySpread).join(",");
                const viaRest = Object.keys(rest).join(",");
                try { Object.keys(new Uint8Array(2)); } catch (e) { const x: any = e; if (x.name === "TypeError") failed++; }
                const viaClass = Object.keys(new Item()).join(",");
                return [failed, Object.keys(source)[0], viaSpread, viaEmpty, viaRest, viaClass];
            }
            function invokeOwn(route: string): any {
                const input = { beta: 1 };
                return route === "alias" ? alias(input) : route === "extracted" ? extracted(input) : direct(input);
            }
            """);
        var vm = new Vm();
        foreach (string name in new[] { "direct", "alias", "extracted" })
        {
            var fn = Assert.Single(module.Functions, f => f.Name == name);
            var ops = DecodeCalls(fn).ToArray();
            // Aliases may still initialize their ordinary erased class-value slot.
            // The placeholder is not the selected method and is not callable.
            if (name != "extracted")
            {
                Assert.Equal((Opcodes.Call, Native, 1), Assert.Single(ops, op => op.Item1 == Opcodes.Call));
                Assert.DoesNotContain(ops, op => op.Item1 is Opcodes.CallVirt or Opcodes.CallDynamic);
                Assert.DoesNotContain(ops, op => op.Item1 == Opcodes.LoadFunc && op.Item2 == Native);
            }
            else
            {
                Assert.Equal((Opcodes.LoadFunc, Native, 0), Assert.Single(ops,
                    op => op.Item1 == Opcodes.LoadFunc && op.Item2 == Native));
                Assert.Equal((Opcodes.CallDynamic, "", 1), Assert.Single(ops, op => op.Item1 == Opcodes.CallDynamic));
                Assert.DoesNotContain(ops, op => op.Item1 is Opcodes.Call or Opcodes.CallVirt);
            }
            AssertKeys(vm.Execute(module, "invokeOwn", [TsValue.FromString(name)]), "beta");
        }
        foreach (string n in new[] { "local", "branch", "json", "jsonComputed" })
            Assert.DoesNotContain(Native, Assert.Single(module.Functions, f => f.Name == n).StringConstants);
        Assert.Equal("13", vm.Execute(module, "local")?.ToString());
        Assert.Equal("local", Assert.IsType<TsStringValue>(vm.Execute(module, "branch")).Value);
        Assert.Equal("""{"beta":1}""", Assert.IsType<TsStringValue>(vm.Execute(module, "json")).Value);
        // RT-55 stage 2: calling a non-function value is a script TypeError, no longer a host InvalidOperationException.
        Assert.Contains("is not a function", Assert.Throws<TypeSharpScriptException>(() => vm.Execute(module, "jsonComputed")).Message);
        var result = Assert.IsType<TsArrayValue>(vm.Execute(module, "fences")).Value;
        Assert.Equal("1", result.Get(0).ToString()); // only the Uint8Array is still unsupported
        Assert.Equal("beta", Assert.IsType<TsStringValue>(result.Get(1)).Value);
        Assert.Equal("alpha,beta", result.Get(2).ToString());
        Assert.Equal("alpha,gamma", result.Get(3).ToString());
        Assert.Equal("", result.Get(4).ToString());
        Assert.Equal("title", result.Get(5).ToString());

        ImageLifecycle(vm);

        foreach (var source in new[] {
            "function f(): any { return keys({ beta: 1 }); }",
            "function f(): any { let a = Object; return a.keys({ beta: 1 }); }",
            "function f(): any { let a = Object; const b = a; return b.keys({ beta: 1 }); }",
            "export const a = Object; function f(): any { return a.keys({ beta: 1 }); }",
            "const a = Object; export { a as expose }; function f(): any { return a.keys({ beta: 1 }); }"
        })
        {
            var (binder, _) = Bind(source);
            Assert.True(binder.Diagnostics.HasErrors);
        }
        var shadow = Compile("""
            const a = 1; export { a as expose };
            function inner(): any { const a = Object; return a.keys({ beta: 1 }); }
            """);
        AssertKeys(vm.Execute(shadow, "inner"), "beta");
    }

    private static void ImageLifecycle(Vm vm)
    {
        var outside = Compile("""
            function make(): any { return { beta: 1, alpha: 2, gamma: 3 }; }
            function move(o: any): any { delete o.alpha; o.alpha = 4; return o; }
            function decoy(): any { return { label: "<object-keys>::keys" }; }
            function control(): any { return { label: "keys text control" }; }
            function* detached(): any { yield { delta: 1 }; }
            async function* asyncDetached(): any { yield { epsilon: 1 }; }
            """);
        var inside = Compile("""
            function make(): any { return { beta: 1, alpha: 2, gamma: 3 }; }
            function inspect(o: any): any {
                const keys = Object.keys;
                try { return keys(o); }
                catch (e) { const error: any = e; return error.name; }
            }
            function* same(): any { yield { delta: 1 }; }
            function runSame(): any { return inspect(same().next().value); }
            function resume(g: any): any { return inspect(g.next().value); }
            async function resumeAsync(g: any): any { const step: any = await g.next(); return inspect(step.value); }
            """);

        Assert.Contains(outside.Functions, fn => fn.StringConstants.Contains(Native));
        Assert.DoesNotContain(outside.Functions.SelectMany(DecodeCalls), op => op.Item2 == Native);
        Assert.DoesNotContain(inside.Functions.SelectMany(DecodeCalls),
            op => op.Item1 == Opcodes.Call && op.Item2 == Native);
        Assert.Contains(inside.Functions.SelectMany(DecodeCalls),
            op => op.Item1 == Opcodes.LoadFunc && op.Item2 == Native);

        using var context = vm.CreateContext();
        TsValue Run(BytecodeModule image, string entry, params TsValue[] args) =>
            Assert.IsAssignableFrom<TsValue>(vm.Execute(image, entry, args, context));
        // Untracked but never-deleted objects of an older image enumerate in Fields order;
        // one that lost a key is no longer trustworthy and is refused.
        var old = Run(outside, "make");
        AssertKeys(Run(inside, "inspect", old), "beta", "alpha", "gamma");
        var dirty = Run(outside, "make");
        Run(outside, "move", dirty);
        Assert.Equal("TypeError", Run(inside, "inspect", dirty).ToString());
        var fresh = Run(inside, "make");
        Run(outside, "move", fresh);
        AssertKeys(Run(inside, "inspect", fresh), "beta", "gamma", "alpha");
        AssertKeys(Run(inside, "inspect", Run(outside, "make")), "beta", "alpha", "gamma");

        long before = vm.Heap.LogicalBytes;
        var decoy = Run(outside, "decoy");
        long decoyDelta = vm.Heap.LogicalBytes - before;
        before = vm.Heap.LogicalBytes;
        Run(outside, "control");
        Assert.Equal(decoyDelta, vm.Heap.LogicalBytes - before);
        AssertKeys(Run(inside, "inspect", decoy), "label");

        AssertKeys(Run(inside, "runSame"), "delta");
        AssertKeys(Run(inside, "resume", Run(outside, "detached")), "delta");
        var resumed = Assert.IsType<TsPromiseValue>(Run(inside, "resumeAsync", Run(outside, "asyncDetached")));
        AssertKeys(resumed.Await(), "epsilon");
    }

    private static void AssertKeys(TsValue? value, params string[] expected)
    {
        var array = Assert.IsType<TsArrayValue>(value).Value;
        Assert.Equal(expected.Length, array.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.False(array.IsHole(i));
            Assert.Equal(expected[i], Assert.IsType<TsStringValue>(array.Get(i)).Value);
        }
    }

    private static IEnumerable<(byte, string, int)> DecodeCalls(BytecodeFunction fn)
    {
        var bytes = fn.Instructions;
        for (int pos = 0; pos < bytes.Length; pos += OpcodeFormats.InstructionSize(bytes[pos]))
        {
            byte op = bytes[pos];
            if (op is not (Opcodes.Call or Opcodes.LoadFunc or Opcodes.CallDynamic or Opcodes.CallVirt)) continue;
            int a = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos + 1, 4));
            yield return (op, op == Opcodes.CallDynamic ? "" : fn.StringConstants[a],
                op == Opcodes.CallDynamic ? a : op is Opcodes.Call or Opcodes.CallVirt ?
                    BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos + 5, 4)) : 0);
        }
    }

    private static (Binder, BoundSourceFile) Bind(string source)
    {
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(source).Tokenize());
        var program = parser.Parse();
        Assert.Empty(parser.Diagnostics);
        var binder = new Binder();
        return (binder, binder.Bind(program));
    }

    private static BytecodeModule Compile(string source)
    {
        var (binder, program) = Bind(source);
        Assert.False(binder.Diagnostics.HasErrors, string.Join("; ", binder.Diagnostics.All));
        var module = BytecodeCompiler.Compile(new IRGenerator().Generate(program));
        BytecodeVerifier.Verify(module);
        return module;
    }
}
