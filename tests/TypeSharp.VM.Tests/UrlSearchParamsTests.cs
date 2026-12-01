using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using static TypeSharp.VM.Tests.UriTestHarness;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Context = TypeSharp.VM.Interpreter.ExecutionContext;
using Limits = TypeSharp.VM.Interpreter.VMRuntimeLimits;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

public sealed class UrlSearchParamsTests
{
    [Fact]
    public void ParseAndAccessors() =>
        Assert.Equal("1|1,3|true|3|b=2|null", Run(
            "const p = new URLSearchParams('?a=1&b=2&a=3'); const r = p.get('a') + '|' + p.getAll('a').join(',') + '|' + p.has('b') + '|' + p.size; p.delete('a'); return r + '|' + p.toString() + '|' + p.get('zz');"));

    [Fact]
    public void ForEachEntriesKeysValues() =>
        Assert.Equal("a=1;b=2;|a,b|1,2|a:1,b:2", Run(
            "const p = new URLSearchParams('a=1&b=2'); let s = ''; p.forEach((v: string, k: string) => { s += k + '=' + v + ';'; }); " +
            "return s + '|' + p.keys().join(',') + '|' + p.values().join(',') + '|' + p.entries().map((e: string[]) => e[0] + ':' + e[1]).join(',');"));

    [Theory]
    [InlineData("a=b+c%20d%zz", "b c d%zz")]
    [InlineData("a=%E2%82%AC", "€")]
    [InlineData("a=%FF", "�")]
    [InlineData("a=%", "%")]
    [InlineData("a=%4", "%4")]
    public void LossyDecode(string query, string expected) =>
        Assert.Equal(expected, Text("const p = new URLSearchParams(input); return p.get('a');", query));

    [Theory]
    [InlineData("a=1&a=2", "2:1")]
    [InlineData("=x", "1:x")]
    [InlineData("=", "1:")]
    [InlineData("a", "1:")]
    [InlineData("&&a=1&", "1:1")]
    [InlineData("", "0:")]
    public void EdgeParse(string query, string expected) =>
        Assert.Equal(expected, Text("const p = new URLSearchParams(input); const e = p.entries(); return p.size + ':' + (e.length > 0 ? e[0][1] : '');", query));

    [Fact]
    public void SerializerSet()
    {
        Assert.Equal("q=a+b&r=%C3%A9&s=%27%7E%21%28%29*", Run(
            "const p = new URLSearchParams(); p.append('q', 'a b'); p.append('r', 'é'); p.append('s', \"'~!()*\"); return p.toString();"));
        Assert.Equal("a=%EF%BF%BD", Run("const p = new URLSearchParams(); p.append('a', '\\uD800'); return p.toString();"));
    }

    [Fact]
    public void SetSortDeleteHas()
    {
        Assert.Equal("a=9&b=2", Run("const p = new URLSearchParams('a=1&b=2&a=3'); p.set('a', '9'); return p.toString();"));
        Assert.Equal("B=0&a=2&a=1&b=2", Run("const p = new URLSearchParams('b=2&a=2&a=1&B=0'); p.sort(); return p.toString();"));
        Assert.Equal("a=3", Run("const p = new URLSearchParams('a=1&a=3&a=1'); p.delete('a', '1'); return p.toString();"));
        Assert.Equal("true|false", Run("const p = new URLSearchParams('a=3'); return p.has('a', '3') + '|' + p.has('a', '4');"));
    }

    [Fact]
    public void ConstructorForms()
    {
        Assert.Equal("x=1&y=a+b", Run("return new URLSearchParams({ x: '1', y: 'a b' }).toString();"));
        Assert.Equal("k=v&k=w", Run("return new URLSearchParams([['k','v'],['k','w']]).toString();"));
        Assert.Equal("a=1", Run("const o = new URLSearchParams('a=1'); const c = new URLSearchParams(o); o.append('z','1'); return c.toString();"));
        Assert.Equal("%3Fa=1", Run("return new URLSearchParams('??a=1').toString();"));
        Assert.Equal("", Run("return new URLSearchParams(undefined).toString();"));
        Assert.Equal("null=", Run("return new URLSearchParams(null).toString();"));
        Assert.Equal("1=y&2=x&b=1&a=2", Run("return new URLSearchParams({ b: '1', a: '2', 2: 'x', 1: 'y' }).toString();"));
        Assert.Equal("TypeError", Run("try { new URLSearchParams([['a']]); return 'no'; } catch (e: any) { return e.name; }"));
        Assert.Equal("a=1", Run("return new URLSearchParams({ a: 1 }).toString();"));
    }

    [Fact]
    public void ForOfAndSpread()
    {
        Assert.Equal("a=1;b=2;", Run("const p = new URLSearchParams('a=1&b=2'); let s = ''; for (const e of p) { s += e[0] + '=' + e[1] + ';'; } return s;"));
        Assert.Equal("2", Run("const p = new URLSearchParams('a=1&b=2'); const arr = [...p]; return '' + arr.length;"));
        Assert.Equal("a=1;b=2;", Run("const p = new URLSearchParams('a=1&b=2'); let s = ''; for (const e of p.entries()) { s += e[0] + '=' + e[1] + ';'; } return s;"));
    }

    [Fact]
    public void UserClassNamedUrlSearchParamsWins() =>
        Assert.Equal("user3", Program("class URLSearchParams { n: number; constructor(n: number) { this.n = n; } get(k: string): string { return 'user' + this.n; } } function main(): any { return new URLSearchParams(3).get('a'); }"));

    [Fact]
    public void SortIsOrdinaryByCodeUnitSoSurrogatePairsPrecedeFFFF() =>
        Assert.Equal("2:1;", Run(
            "const p = new URLSearchParams(); p.append('\\uFFFF', '3'); p.append('\\uD800\\uDC00', '1'); p.sort(); " +
            "const e = p.entries(); return e[0][0].length + ':' + e[0][1] + ';';"));

    [Fact]
    public void StableSortKeepsEqualNameOrder() =>
        Assert.Equal("a=2&a=1&b=0", Run("const p = new URLSearchParams('b=0&a=2&a=1'); p.sort(); return p.toString();"));

    [Fact]
    public void UndefinedSecondArgumentMeansAbsent()
    {
        Assert.Equal("", Run("const p = new URLSearchParams('a=1&a=2'); p.delete('a', undefined); return p.toString();"));
        Assert.Equal("true", Run("const p = new URLSearchParams('a=1'); return '' + p.has('a', undefined);"));
    }

    [Fact]
    public void ForEachIsLiveAndArgumentsAreCoerced()
    {
        Assert.Equal("a=1;b=2;c=3;", Run("const p = new URLSearchParams('a=1&b=2'); let s = ''; p.forEach((v: string, k: string) => { s += k + '=' + v + ';'; if (k === 'a') p.append('c', '3'); }); return s;"));
        Assert.Equal("n=1&u=undefined&t=true", Run("const p = new URLSearchParams(); p.append('n', 1); p.append('u', undefined); p.append('t', true); return p.toString();"));
    }

    [Fact]
    public void MemoryLimitIsRangeError()
    {
        const string source = "function main(): any { try { const p = new URLSearchParams(); for (let i = 0; i < 100000; i++) { p.append('key' + i, 'value'); } return 'no'; } catch (e: any) { return e.name; } }";
        var tokens = new Lexer(source).Tokenize();
        var bound = new Binder().Bind(new Parser(tokens).Parse());
        var module = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        var vm = new Vm();
        using var ctx = new Context(new Limits { MaximumMemoryBytes = 1_000_000 }, new TsHeap(1_000_000));
        Assert.Equal("RangeError", Assert.IsType<TsStringValue>(vm.Execute(module, "main", null, context: ctx)).Value);
        Assert.True(ctx.Heap.LogicalBytes <= 1_000_000);
    }

    [Fact]
    public void ArrayFromYieldsSnapshotPairsAndSupportsMapper()
    {
        Assert.Equal("2:a=1;b=2;", Run("const p = new URLSearchParams('a=1&b=2'); const arr = Array.from(p); let s = ''; for (let i = 0; i < arr.length; i++) { s += arr[i][0] + '=' + arr[i][1] + ';'; } return arr.length + ':' + s;"));
        Assert.Equal("a,b", Run("const p = new URLSearchParams('a=1&b=2'); return Array.from(p, (e: string[]) => e[0]).join(',');"));
    }

    [Fact]
    public void JsonStringifyOfInstanceIsEmptyObject() =>
        Assert.Equal("{}", Run("const p = new URLSearchParams('a=1&b=2'); return JSON.stringify(p);"));

    [Fact]
    public void LogicalBytesChargePerStoredPair()
    {
        const string source = "function main(): any { const p = new URLSearchParams(); p.append('ab', 'cde'); return p.size; }";
        var bound = new Binder().Bind(new Parser(new Lexer(source).Tokenize()).Parse());
        var module = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        using var baseline = new Context(new Limits { MaximumMemoryBytes = 1_000_000 }, new TsHeap(1_000_000));
        new Vm().Execute(BytecodeCompiler.Compile(new IRGenerator().Generate(new Binder().Bind(new Parser(new Lexer("function main(): any { const p = new URLSearchParams(); return p.size; }").Tokenize()).Parse()))), "main", null, context: baseline);
        using var ctx = new Context(new Limits { MaximumMemoryBytes = 1_000_000 }, new TsHeap(1_000_000));
        new Vm().Execute(module, "main", null, context: ctx);
        Assert.Equal(64 + 2 * (2 + 3), ctx.Heap.LogicalBytes - baseline.Heap.LogicalBytes);
    }

    [Fact]
    public void CopyConstructorIsIndependent() =>
        Assert.Equal("a=1|a=1&b=2", Run("const p = new URLSearchParams('a=1'); const q = new URLSearchParams(p); q.append('b', '2'); return p.toString() + '|' + q.toString();"));

    [Fact]
    public void MapConstructorReadsEntries() =>
        Assert.Equal("a=1&b=2", Run("const m = new Map<string, string>(); m.set('a', '1'); m.set('b', '2'); return new URLSearchParams(m).toString();"));

    [Fact]
    public void StringConversionGivesQueryString()
    {
        Assert.Equal("a=1&b=2", Run("const p = new URLSearchParams('a=1&b=2'); return '' + p;"));
        Assert.Equal("q=a=1", Run("const p = new URLSearchParams('a=1'); return `q=${p}`;"));
        Assert.Equal("a=1", Run("const p = new URLSearchParams('a=1'); return String(p);"));
    }
}
