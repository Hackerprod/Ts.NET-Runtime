using TypeSharp.Hosting;
using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.Tests;

public sealed class RegExpNativeSurfaceTests
{
    [Fact]
    public void CursorUsesUtf16OffsetsAndRemainsPerNominalValue()
    {
        var values = Array(Run("""
            function make():any { return /a/g; }
            function main():any {
                let a:any=make(); let b:any=make();
                let initial=a.lastIndex;
                let first=a.test('😀a');
                let end=a['lastIndex'];
                let miss=a.test('😀a');
                let reset=a.lastIndex;
                let sticky:any=/a/y;
                sticky.lastIndex=1;
                let anchored=sticky.test('ba');
                let zero:any=/b*/g;
                zero.lastIndex=1;
                return [initial,first,end,miss,reset,b.lastIndex,anchored,sticky.lastIndex,zero.test('ac'),zero.lastIndex];
            }
            """));
        Assert.Equal(0d, Number(values.Get(0)));
        Assert.True(Bool(values.Get(1)));
        Assert.Equal(3d, Number(values.Get(2)));
        Assert.False(Bool(values.Get(3)));
        Assert.Equal(0d, Number(values.Get(4)));
        Assert.Equal(0d, Number(values.Get(5)));
        Assert.True(Bool(values.Get(6)));
        Assert.Equal(2d, Number(values.Get(7)));
        Assert.True(Bool(values.Get(8)));
        Assert.Equal(1d, Number(values.Get(9)));
    }

    [Fact]
    public void ComputedOptionalCallKeepsReceiverAndDetachedValueChecksBrand()
    {
        var values = Array(Run("""
            let hits:string='';
            function key():string { hits=hits+'k'; return 'test'; }
            function arg():string { hits=hits+'a'; return 'a'; }
            function main():any {
                let r:any=/a/g;
                let ok=r?.[key()](arg());
                let f=r.test;
                let err:any='none';
                try { f(r,'a'); } catch(e) { let caught:any=e; err=caught.name; }
                return [ok,hits,r.lastIndex,err,/^undefined$/.test()];
            }
            """));
        Assert.True(Bool(values.Get(0)));
        Assert.Equal("ka", Text(values.Get(1)));
        Assert.Equal(1d, Number(values.Get(2)));
        Assert.Equal("TypeError", Text(values.Get(3)));
        Assert.True(Bool(values.Get(4)));
    }

    [Fact]
    public void CachedManagedCallDoesNotConsumeNativeRegExp()
    {
        var values = Array(Run("""
            class Probe { test(x:any):boolean { return false; } }
            function same(r:any):any { return r.test('a'); }
            function main():any {
                let m:any=new Probe(); let a:any=/a/; let o:any={test:(x:any)=>false};
                return [same(m),same(a),same(o),same(a),same(m)];
            }
            """));
        Assert.Equal(new[]{false,true,false,true,false},
            Enumerable.Range(0,values.Count).Select(i=>Bool(values.Get(i))).ToArray());
    }

    [Fact]
    public void LiteralSpacesTemplateAndDivisionKeepTheirSeparateRoutes()
    {
        var values = Array(Run("""
            function main():any {
                return [String(/ a /i), /^[a b]$/.test(' '), `v:${/^a  b$/i.test('A  B')}`, 12 / 3];
            }
            """));
        Assert.Equal("/ a /i",Text(values.Get(0)));
        Assert.True(Bool(values.Get(1)));
        Assert.Equal("v:true",Text(values.Get(2)));
        Assert.Equal(4d,Number(values.Get(3)));
    }

    [Fact]
    public async Task PublicHostingReturnsCanonicalReferenceAndLeavesClrRegexStateless()
    {
        var folder = Path.Combine(Path.GetTempPath(), "typesharp-regex-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var source = Path.Combine(folder,"app.ts");
            await File.WriteAllTextAsync(source, """
                interface RegExp { lastIndex:number; test(input:any):boolean; }
                export function typed():any {
                    let r:RegExp=/a/g; let f=r.test; return [r,f];
                }
                export function reference(r:any):any { return r.test; }
                export function inject(r:any):any { r.lastIndex=1; return [r.test('ba'),r.lastIndex]; }
                """);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(source).BuildAsync();
            var typed = Array(runtime.Invoke("typed"));
            var rx = Assert.IsType<TsRegexValue>(typed.Get(0));
            var reference = Assert.IsType<TsFunctionValue>(typed.Get(1));
            Assert.Same(reference,runtime.Invoke("reference",[rx]));
            var raw = rx.Regex;
            var result = Array(runtime.Invoke("inject",[rx]));
            Assert.True(Bool(result.Get(0)));
            Assert.Equal(2d,Number(result.Get(1)));
            Assert.Same(raw,rx.RawValue);
            Assert.Equal("/a/g",rx.ToString());
            Assert.True(rx.Test("a"));
            Assert.True(rx.Test("a"));
        }
        finally { Directory.Delete(folder,true); }
    }

    [Theory]
    [InlineData("source", "a")]
    [InlineData("flags", "gim")]
    [InlineData("global", "true")]
    [InlineData("ignoreCase", "true")]
    [InlineData("multiline", "true")]
    [InlineData("dotAll", "false")]
    [InlineData("unicode", "false")]
    [InlineData("sticky", "false")]
    [InlineData("hasIndices", "false")]
    [InlineData("unicodeSets", "false")]
    public void MetadataUsesOneReadOnlySurface(string name, string expected)
    {
        var values = Array(Run($$"""
            function main():any {
                let r:any=/a/mig;
                let key:string='{{name}}';
                let dot:any=r.{{name}};
                let bracket:any=r['{{name}}'];
                let computed:any=r[key];
                let dotError:any;
                let indexError:any;
                try { r.{{name}}=1; } catch(e) { dotError=e; }
                try { r[key]=2; } catch(e) { indexError=e; }
                let dotDelete=delete r.{{name}};
                let indexDelete=delete r[key];
                return [dot,bracket,computed,dotError.name,indexError.name,dotError.message,indexError.message,
                        dotDelete,indexDelete,'{{name}}' in r,r[key],r.lastIndex];
            }
            """));
        foreach (var i in new[] { 0, 1, 2, 10 })
        {
            if (bool.TryParse(expected, out var flag))
                Assert.Equal(flag, Bool(values.Get(i)));
            else
                Assert.Equal(expected, Text(values.Get(i)));
        }
        Assert.Equal("TypeError", Text(values.Get(3)));
        Assert.Equal("TypeError", Text(values.Get(4)));
        Assert.Contains(name, Text(values.Get(5)));
        Assert.Contains(name, Text(values.Get(6)));
        Assert.True(Bool(values.Get(7)));
        Assert.True(Bool(values.Get(8)));
        Assert.True(Bool(values.Get(9)));
        Assert.Equal(0d, Number(values.Get(11)));
    }

    [Fact]
    public void MetadataStoreRejectsAfterRhsAndKeyConversionAndDeleteDoesNotConvertObjects()
    {
        var values = Array(Run("""
            function main():any {
                let trace:string='';
                let r:any=/a/i;
                let other:any=/x/m;
                let sentinel:any={tag:'sentinel'};
                let key:any={toString:()=>{ trace=trace+'C'; return 'source'; }};
                let throwing:any={toString:()=>{ trace=trace+'T'; throw sentinel; }};
                function recv():any { trace=trace+'R'; return r; }
                function selector():any { trace=trace+'K'; return key; }
                function rhs():any { trace=trace+'V'; return 1; }
                function abort():any { trace=trace+'A'; throw sentinel; }
                let rejected:any;
                let rhsSame=false;
                let keySame=false;
                try { recv()[selector()]=rhs(); } catch(e) { let x:any=e; rejected=x.name; }
                try { recv()[selector()]=abort(); } catch(e) { rhsSame=e===sentinel; }
                try { recv()[throwing]=rhs(); } catch(e) { keySame=e===sentinel; }
                let objectDelete=delete recv()[selector()];
                let primitiveDelete=delete r[false];
                r.lastIndex='7';
                let matched=r.test('A');
                let neighbor:any={source:'old'};
                neighbor.source='new';
                return [trace,rejected,rhsSame,keySame,objectDelete,primitiveDelete,matched,r.lastIndex,
                        r.source,other.source,other.flags,neighbor.source,'Source' in r];
            }
            """));
        Assert.Equal("RKVCRKARVTRK", Text(values.Get(0)));
        Assert.Equal("TypeError", Text(values.Get(1)));
        Assert.True(Bool(values.Get(2)));
        Assert.True(Bool(values.Get(3)));
        Assert.False(Bool(values.Get(4)));
        Assert.False(Bool(values.Get(5)));
        Assert.True(Bool(values.Get(6)));
        Assert.Equal("7", Text(values.Get(7)));
        Assert.Equal("a", Text(values.Get(8)));
        Assert.Equal("x", Text(values.Get(9)));
        Assert.Equal("m", Text(values.Get(10)));
        Assert.Equal("new", Text(values.Get(11)));
        Assert.False(Bool(values.Get(12)));
    }

    [Fact]
    public void GeneratorKeepsMetadataAndCursorAcrossSuspension()
    {
        var values = Array(Run("""
            function* values():any {
                let r:any=/b/ig;
                yield r.source;
                yield r.flags;
                yield 'hasIndices' in r;
                yield r.test('B');
                yield r.lastIndex;
            }
            function main():any {
                let g:any=values();
                return [g.next().value,g.next().value,g.next().value,g.next().value,g.next().value];
            }
            """));
        Assert.Equal("b", Text(values.Get(0)));
        Assert.Equal("gi", Text(values.Get(1)));
        Assert.True(Bool(values.Get(2)));
        Assert.True(Bool(values.Get(3)));
        Assert.Equal(1d, Number(values.Get(4)));
    }

    private static TsValue? Run(string source)
    {
        var toks=new Lexer(source).Tokenize();
        Assert.DoesNotContain(toks,t=>t.Kind==TokenKind.Error);
        var parser=new Parser(toks);
        var binder=new Binder();
        var tree=binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var module=BytecodeCompiler.Compile(new IRGenerator().Generate(tree));
        BytecodeVerifier.Verify(module);
        return new Vm().Execute(module,"main");
    }

    private static TsArray Array(TsValue? value) => Assert.IsType<TsArrayValue>(value).Value;
    private static bool Bool(TsValue value) => Assert.IsType<TsBoolValue>(value).Value;
    private static string Text(TsValue value) => Assert.IsType<TsStringValue>(value).Value;
    private static double Number(TsValue value) => value switch
    {
        TsInt32Value v => v.Value,
        TsInt64Value v => v.Value,
        _ => Assert.IsType<TsFloat64Value>(value).Value,
    };
}
