using TypeSharp.Hosting;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-12-a: an uncaught script throw reaches the host as a TypeSharpScriptException
// (still an InvalidOperationException, same message text, original as InnerException).
public sealed class ScriptExceptionHostTests
{
    private const string Source = """
        export function boomError(): number { throw new Error("from a"); }
        export function boomString(): number { throw "str"; }
        export function boomNumber(): number { throw 42; }
        export function boomObject(): number { throw { code: 5, tag: "x", nested: { n: [1, 2] } }; }
        export function boomRange(): number { const o: any = JSON.parse("{"); return 0; }
        export function fine(): number { return 7; }
        export async function boomAsync(): Promise<number> { throw new Error("rejected"); }
        """;

    private static async Task<TypeSharpRuntime> Build(string source)
    {
        var dir = Directory.CreateTempSubdirectory("ts-rt12a-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "app.ts"), source);
            return await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName).BuildAsync();
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ErrorThrowKeepsMessageAndAddsSnapshot()
    {
        await using var runtime = await Build(Source);
        var ex = Assert.Throws<TypeSharpScriptException>(() => runtime.Invoke("boomError"));
        Assert.IsAssignableFrom<InvalidOperationException>(ex);
        Assert.Equal("from a", ex.Message);
        Assert.Equal("from a", ex.ScriptMessage);
        Assert.Equal("Error", ex.ScriptClassName);
        Assert.Equal("Error", ex.Name);
        Assert.IsType<TsThrownException>(ex.InnerException);
        Assert.Equal("from a", ex.Fields["message"]);
        Assert.Null(ex.ThrownPrimitive);
    }

    [Fact]
    public async Task PrimitiveThrowsKeepTheirMessageText()
    {
        await using var runtime = await Build(Source);
        var s = Assert.Throws<TypeSharpScriptException>(() => runtime.Invoke("boomString"));
        Assert.Equal("str", s.Message);
        Assert.Equal("str", s.ThrownPrimitive);
        Assert.Null(s.ScriptClassName);
        Assert.Empty(s.Fields);
        var n = Assert.Throws<TypeSharpScriptException>(() => runtime.Invoke("boomNumber"));
        Assert.Equal("42", n.Message);
        Assert.Equal(42, Convert.ToInt32(n.ThrownPrimitive));
        Assert.Null(n.ScriptMessage);
    }

    [Fact]
    public async Task ObjectThrowSnapshotsFieldsInOrder()
    {
        await using var runtime = await Build(Source);
        var ex = Assert.Throws<TypeSharpScriptException>(() => runtime.Invoke("boomObject"));
        // Message text unchanged from before: ToString of the thrown object.
        Assert.Equal(new TsObject("Object").ToString(), ex.Message);
        Assert.Equal(["code", "tag", "nested"], ex.Fields.Keys.ToArray());
        Assert.Equal(5, Convert.ToInt32(ex.Fields["code"]));
        Assert.Equal("x", ex.Fields["tag"]);
        var nested = Assert.IsType<Dictionary<string, object?>>(ex.Fields["nested"]);
        var items = Assert.IsType<object?[]>(nested["n"]);
        Assert.Equal(2, items.Length);
        Assert.Null(ex.ScriptMessage);
    }

    [Fact]
    public async Task VmRaisedErrorCarriesItsClass()
    {
        await using var runtime = await Build(Source);
        var ex = Assert.Throws<TypeSharpScriptException>(() => runtime.Invoke("boomRange"));
        Assert.IsAssignableFrom<InvalidOperationException>(ex);
        Assert.Equal("SyntaxError", ex.ScriptClassName);
        Assert.Equal(ex.ScriptClassName, ex.Name);
        Assert.False(string.IsNullOrEmpty(ex.Message));
    }

    [Fact]
    public async Task InvokeAsyncSurfacesTheSameException()
    {
        await using var runtime = await Build(Source);
        var ex = await Assert.ThrowsAsync<TypeSharpScriptException>(() => runtime.InvokeAsync<int>("app", "boomAsync"));
        Assert.Equal("rejected", ex.Message);
        Assert.Equal("Error", ex.ScriptClassName);
        var sync = await Assert.ThrowsAsync<TypeSharpScriptException>(() => runtime.InvokeAsync<int>("app", "boomString"));
        Assert.Equal("str", sync.Message);
        Assert.IsAssignableFrom<InvalidOperationException>(sync);
    }

    [Fact]
    public async Task NormalResultsAreUnaffected()
    {
        await using var runtime = await Build(Source);
        Assert.Equal(7, Convert.ToInt32(Assert.IsAssignableFrom<TsValue>(runtime.Invoke("fine")).RawValue));
    }
}
