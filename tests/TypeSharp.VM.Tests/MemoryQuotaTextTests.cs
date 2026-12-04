using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.VM.Tests;

// RT-85: error messages and byte array text. The shared array below has 2^16 leaves: its text is
// 131,071 characters, so a build without the checks stays well under a megabyte.
public sealed partial class MemoryQuotaMaterializationTests
{
    private const string Dag = "let a:any=[1,1]; for(let i=0;i<15;i++) a=[a,a]; ";
    private const string Bytes = "const u=new Uint8Array(40000); const t:any=u; ";

    [Theory]
    [InlineData("return new Error(a).message.length;")]
    [InlineData("return new TypeError(a).message.length;")]
    [InlineData("const e:any=new Error(); e.message=a; return e.stack.length;")]
    [InlineData("const e:any=new Error(); e.message=a; return e.toString().length;")]
    [InlineData("const e:any=new Error(); e.name=a; return (''+e).length;")]
    [InlineData("const f:any=String; return f(a).length;")]
    [InlineData("return String(a).length;")]
    [InlineData("try { new Error(a); } catch(x) { return 0; } return 1;")]
    [InlineData("return encodeURIComponent(a).length;")]
    [InlineData("return /x/.test(a) ? 1 : 0;")]
    public void ASharedArrayCannotExpandIntoAnUnboundedMessage(string body) =>
        Refused($"function main():any {{ {Dag}{body} }}");

    [Theory]
    [InlineData("const x:any[]=[1,[2,null,3]]; return new Error(x).message;", "1,2,,3")]
    [InlineData("const e:any=new Error('x'); e.message=[4,5]; return e.toString();", "Error: 4,5")]
    [InlineData("const x:any[]=[1,[2]]; const f:any=String; return f(x);", "1,2")]
    [InlineData("const a:any=[1]; a.push(a); return new RangeError(a).message;", "1,")]
    [InlineData("return new Error(new Uint8Array([1,22,255])).message;", "1,22,255")]
    [InlineData("const u=new Uint8Array([0,9,10,99,100,255]); const t:any=u; return `${u}|`+t+'|'+String(u)+'|'+[u,u].join(';')+'|'+String(new Uint8Array(0));",
        "0,9,10,99,100,255|0,9,10,99,100,255|0,9,10,99,100,255|0,9,10,99,100,255;0,9,10,99,100,255|")]
    [InlineData("const x:any[]=[1,[2,null],{}]; try { const n:any=undefined; n[x]; } catch(e:any) { return e.message; } return '';",
        "Cannot read properties of undefined (reading '1,2,,[object Object]')")]
    [InlineData("try { const n:any=null; n['key']=1; } catch(e:any) { return e.message; } return '';",
        "Cannot set properties of null (setting 'key')")]
    public void TextWithinTheQuotaIsUnchanged(string body, string expected) =>
        Assert.Equal(expected, Run($"function main():any {{ {body} }}").Result?.ToString());

    [Theory]
    [InlineData("try { n[a]; } catch(e:any) { return e.message; }")]
    [InlineData("try { const s:any='k'.repeat(30000); n[s]; } catch(e:any) { return e.message; }")]
    [InlineData("try { n[new Uint8Array(40000)]=1; } catch(e:any) { return e.message; }")]
    public void ANullishKeyIsCutInItsCatchableError(string statement)
    {
        var message = Run($"function main():any {{ {Dag}const n:any=undefined; {statement} return ''; }}").Result!.ToString()!;
        Assert.StartsWith("Cannot ", message);
        Assert.EndsWith("...')", message);
        Assert.InRange(message.Length, 1024, 1100);
    }

    [Fact]
    public void ACyclicNullishKeyJoinsTheCycleAsNothing() =>
        Assert.Equal("Cannot read properties of undefined (reading '1,')",
            Run("function main():any { const a:any=[1]; a.push(a); try { const n:any=undefined; n[a]; } catch(e:any) { return e.message; } return ''; }")
                .Result?.ToString());

    [Fact]
    public void AnErrorThatContainsItselfStillHasText() =>
        Assert.Equal("Error", Run("function main():any { const e:any=new Error(); e.message=[e]; return e.toString().substring(0,5); }")
            .Result?.ToString());

    [Theory]
    [InlineData("return (''+u).length;")]
    [InlineData("return (u+'').length;")]
    [InlineData("return `${u}`.length;")]
    [InlineData("return (t+'x').length;")]
    [InlineData("let s:any='x'; s+=t; return s.length;")]
    [InlineData("return String(u).length;")]
    [InlineData("const f:any=String; return f(u).length;")]
    [InlineData("return 'x'.concat(t).length;")]
    [InlineData("return [u].join().length;")]
    [InlineData("return ['a','b'].join(t).length;")]
    [InlineData("return new Error(t).message.length;")]
    [InlineData("const f:any=String; return f([t]).length;")]
    [InlineData("return String([t]).length;")]
    [InlineData("try { return (''+u).length; } catch(e) { return 0; }")]
    public void ByteArrayTextIsRefusedBeforeItIsBuilt(string body)
    {
        var image = Compile($"function main():any {{ {Bytes}{body} }}");
        var vm = NewVm();
        Assert.Throws<InvalidOperationException>(() => vm.Execute(image, "main")); // warm up
        long before = GC.GetAllocatedBytesForCurrentThread();
        Refusal(() => vm.Execute(image, "main"));
        // The 40,000 bytes themselves; their text alone would take twice as much again.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000);
    }

    [Theory]
    [InlineData("a.join('')")]
    [InlineData("a.join()")]
    public void AJoinCountsAByteArrayAsOftenAsItRepeatsIt(string join) =>
        Refused($"function main():any {{ const u=new Uint8Array(5000); const a:any[]=[]; for(let i=0;i<100;i++) a.push(u); return {join}.length; }}");

    [Fact]
    public void AThrownByteArrayHasAShortExceptionMessage()
    {
        var image = Compile("function caught():any { try { throw new Uint8Array(40000); } catch(e:any) { return e.length; } } function main():any { throw new Uint8Array(40000); }");
        Assert.Equal(40000, Number(NewVm().Execute(image, "caught")));
        var thrown = Assert.Throws<TypeSharpScriptException>(() => NewVm().Execute(image, "main"));
        Assert.EndsWith(",...", thrown.Message);
        Assert.InRange(thrown.Message.Length, 1, 66_000);
    }

    [Fact]
    public void TheHostConvertsBytesFreelyOutsideACall()
    {
        var result = Run("function main():any { return new Uint8Array(40000); }").Result!;
        Assert.Equal(79_999, result.ToString()!.Length);
    }
}
