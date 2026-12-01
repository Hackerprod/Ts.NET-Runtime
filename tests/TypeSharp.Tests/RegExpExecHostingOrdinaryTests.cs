using TypeSharp.Hosting;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class RegExpExecHostingOrdinaryTests
{
    [Fact]
    public async Task LiteralHitOptionalCaptureAndNullMiss()
    {
        var v = Array(await Run("""
            export function main():any {
                let r=/ab/; let m=r.exec('zabz');
                let o=/(a)(b)?()/.exec('za');
                return [m,m[0],m.length,m.index,m.input,typeof m.groups,
                    o,o[1],typeof o[2],o[3],o.length,o.index,o.input,/ab/.exec('zzz')];
            }
            """));
        Assert.Equal("ab", Text(Array(v.Get(0)).Get(0)));
        Assert.Equal("ab", Text(v.Get(1)));
        Assert.Equal(1d, Number(v.Get(2)));
        Assert.Equal(1d, Number(v.Get(3)));
        Assert.Equal("zabz", Text(v.Get(4)));
        Assert.Equal("undefined", Text(v.Get(5)));
        var captures = Array(v.Get(6));
        Assert.Equal("a", Text(v.Get(7)));
        Assert.False(captures.IsHole(2));
        Assert.Same(TsValue.Void, captures.Get(2));
        Assert.Equal("undefined", Text(v.Get(8)));
        Assert.Equal("", Text(v.Get(9)));
        Assert.Equal(4d, Number(v.Get(10)));
        Assert.Equal(1d, Number(v.Get(11)));
        Assert.Equal("za", Text(v.Get(12)));
        Assert.Same(TsValue.Null, v.Get(13));
    }

    [Fact]
    public async Task TypedTemplateDotAndFixedBracketKeepReceiver()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        const string relative = "templates/standard-ts/types/typesharp-runtime.d.ts";
        while (!File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent ?? throw new InvalidOperationException("Cannot locate standard template declarations");
        var declarations = File.ReadAllText(Path.Combine(root.FullName, relative));
        int start = declarations.IndexOf("interface RegExp {", StringComparison.Ordinal);
        int end = declarations.IndexOf("interface ArrayLike<T>", start, StringComparison.Ordinal);
        var v = Array(await Run(declarations[start..end] + """
            export function main():any {
                let r:RegExp=/^undefined$/;
                let a=r.exec(undefined);
                let b:any=r['exec']();
                let dyn:any=r;
                let c:any=dyn['exec']('undefined');
                if (a===null || b===null) return 'unexpected miss';
                return [a[0],a.index,a['input'],a.groups,a['length'],
                    b[0],b['index'],b.input,b['groups'],c[0],c.index,c['input']];
            }
            """));
        Assert.Equal("undefined", Text(v.Get(0)));
        Assert.Equal(0d, Number(v.Get(1)));
        Assert.Equal("undefined", Text(v.Get(2)));
        Assert.Same(TsValue.Void, v.Get(3));
        Assert.Equal(1d, Number(v.Get(4)));
        Assert.Equal("undefined", Text(v.Get(5)));
        Assert.Equal(0d, Number(v.Get(6)));
        Assert.Equal("undefined", Text(v.Get(7)));
        Assert.Same(TsValue.Void, v.Get(8));
        Assert.Equal("undefined", Text(v.Get(9)));
        Assert.Equal(0d, Number(v.Get(10)));
        Assert.Equal("undefined", Text(v.Get(11)));
    }

    [Fact]
    public async Task GlobalStickyAndTestShareOneCursor()
    {
        var v = Array(await Run("""
            export function main():any {
                let g:any=/a/gu;
                let first=g.test('😀a a');
                let second=g.exec('😀a a');
                let end=g.lastIndex;
                let exhausted=g.test('😀a a');
                let reset=g.lastIndex;
                g.lastIndex=9007199254740991;
                let oversize=g.exec('a');
                let resetOversize=g.lastIndex;
                let y:any=/a/gy;
                y.lastIndex=1;
                let hit=y.exec('baa');
                let after=y.lastIndex;
                let next=y.test('baa');
                y.lastIndex=0;
                let stickyMiss=y.exec('baa');
                let plain:any=/a/; plain.lastIndex='saved';
                let p=plain.exec('ba');
                let empty:any=/a*/g; empty.lastIndex=1;
                let m=empty.exec('bb');
                return [first,second.index,end,exhausted,reset,oversize,resetOversize,hit[0],hit.index,after,
                    next,stickyMiss,y.lastIndex,p.index,plain.lastIndex,m[0],empty.lastIndex];
            }
            """));
        Assert.True(Bool(v.Get(0)));
        Assert.Equal(4d, Number(v.Get(1)));
        Assert.Equal(5d, Number(v.Get(2)));
        Assert.False(Bool(v.Get(3)));
        Assert.Equal(0d, Number(v.Get(4)));
        Assert.Same(TsValue.Null, v.Get(5));
        Assert.Equal(0d, Number(v.Get(6)));
        Assert.Equal("a", Text(v.Get(7)));
        Assert.Equal(1d, Number(v.Get(8)));
        Assert.Equal(2d, Number(v.Get(9)));
        Assert.True(Bool(v.Get(10)));
        Assert.Same(TsValue.Null, v.Get(11));
        Assert.Equal(0d, Number(v.Get(12)));
        Assert.Equal(1d, Number(v.Get(13)));
        Assert.Equal("saved", Text(v.Get(14)));
        Assert.Equal("", Text(v.Get(15)));
        Assert.Equal(1d, Number(v.Get(16)));
    }

    [Fact]
    public async Task ManagedExecAndNativeExecKeepTheirDispatch()
    {
        var v = Array(await Run("""
            class Probe { exec(x:any):string { return 'managed'; } }
            function managedFirst(receiver:any):any { return receiver.exec('a'); }
            function nativeFirst(receiver:any):any { return receiver.exec('a'); }
            export function main():any {
                let m:any=new Probe(); let r:any=/a/;
                return [managedFirst(m),managedFirst(r),managedFirst(m),
                    nativeFirst(r),nativeFirst(m),nativeFirst(r)];
            }
            """));
        Assert.Equal(new[]{ "managed", "a", "managed", "a", "managed", "a" },
            Enumerable.Range(0, 6).Select(i => i is 1 or 3 or 5
                ? Text(Array(v.Get(i)).Get(0)) : Text(v.Get(i))).ToArray());
    }

    private static async Task<TsValue?> Run(string source)
    {
        var folder = Directory.CreateTempSubdirectory("regexp-exec-hosting-");
        try
        {
            var file = Path.Combine(folder.FullName, "main.ts");
            await File.WriteAllTextAsync(file, source);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(file).BuildAsync();
            return runtime.Invoke("main");
        }
        finally { folder.Delete(recursive: true); }
    }

    private static TsArray Array(TsValue? value) => Assert.IsType<TsArrayValue>(value).Value;
    private static string Text(TsValue value) => Assert.IsType<TsStringValue>(value).Value;
    private static bool Bool(TsValue value) => Assert.IsType<TsBoolValue>(value).Value;
    private static double Number(TsValue value) => Convert.ToDouble(value.RawValue);
}
